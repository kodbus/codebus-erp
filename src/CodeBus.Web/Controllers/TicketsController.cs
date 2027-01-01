using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
public class TicketsController : Controller
{
    private readonly BookingService _booking;
    private readonly TripService _trips;
    private readonly SettingsService _settings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly Microsoft.AspNetCore.Hosting.IWebHostEnvironment _env;
    private readonly IAppClock _clock = new CodeBus.Core.Services.SystemClock();
    private readonly AuditService _audit;

    public TicketsController(BookingService booking, TripService trips, SettingsService settings,
        CodeBus.Core.Data.CodeBusDbContext db, Microsoft.AspNetCore.Hosting.IWebHostEnvironment env, AuditService audit)
    {
        _env = env;
        _booking = booking;
        _trips = trips;
        _settings = settings;
        _db = db;
        _audit = audit;
    }

    /// <summary>
    /// البند (نقل التذكرة إلى راكب آخر): يغيّر اسم الراكب ورقمه على التذكرة السارية نفسها، بسبب مكتوب إلزامي،
    /// ولا يُنقل بعد انطلاق الرحلة. التذكرة لا تُحذف ولا يُعاد إصدارها، والمقعد والسعر كما هما.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int id, string? newName, string? newPhone, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var nm = (newName ?? string.Empty).Trim();
        var rs = (reason ?? string.Empty).Trim();
        var ph = new string((newPhone ?? string.Empty).Where(ch => char.IsDigit(ch) || ch == '+').ToArray());
        if (nm.Length < 3)
        {
            TempData["Error"] = "اكتب اسم الراكب الجديد (٣ أحرف على الأقل).";
            return RedirectToAction(nameof(View), new { id });
        }
        if (rs.Length < 3)
        {
            TempData["Error"] = "سبب نقل التذكرة مكتوب وإلزامي.";
            return RedirectToAction(nameof(View), new { id });
        }
        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null) return NotFound();
        if (!Permissions.Has(actor.Role, Capability.BookTicket) || !actor.CanAccessOffice(ticket.OfficeId))
        {
            TempData["Error"] = "هذه التذكرة تخص مكتبًا آخر.";
            return RedirectToAction(nameof(View), new { id });
        }
        if (ticket.Status != TicketStatus.Issued)
        {
            TempData["Error"] = "التذكرة ليست سارية — لا تُنقل.";
            return RedirectToAction(nameof(View), new { id });
        }
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        if (trip is null || trip.DepartureAtUtc <= _clock.UtcNow)
        {
            TempData["Error"] = "انطلق موعد الرحلة — لا يُنقل الراكب بعد الانطلاق.";
            return RedirectToAction(nameof(View), new { id });
        }
        var oldName = ticket.PassengerName;
        var oldPhone = ticket.PassengerPhone ?? "";
        ticket.PassengerName = nm;
        if (ph.Length >= 8) ticket.PassengerPhone = ph;
        _audit.Log(actor, "نقل التذكرة إلى راكب آخر", "Ticket", ticket.Id.ToString(),
            $"من «{oldName}» ({oldPhone}) إلى «{nm}» ({ticket.PassengerPhone}) — السبب: {rs}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = $"نُقلت التذكرة من «{oldName}» إلى «{nm}» — المقعد والسعر كما هما، والسبب مسجّل في التدقيق.";
        return RedirectToAction(nameof(View), new { id });
    }

    /// <summary>تنزيل التذكرة كملف PDF جاهز (بلا نافذة طباعة) بعربي مشكّل.</summary>
    /// <summary>سداد المتبقي على تذكرة.</summary>
    /// <summary>
    /// خصم فئة العميل/قائمة أسعاره لهاتف معيّن وسعر معيّن (البند ٣٣) — يُستخدم لإظهار سطر الخصم قبل الحفظ.
    /// عميل بلا فئة ⇒ نسبة صفر ولا سطر خصم.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> CustomerDiscount(string? phone, decimal price = 0m, CancellationToken ct = default)
    {
        var percent = await _booking.CustomerDiscountPercentAsync(phone, ct);
        var amount = percent <= 0 || price <= 0 ? 0m : decimal.Round(price * percent / 100m, 2);
        return Json(new { percent, amount, hasDiscount = percent > 0 });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Settle(int id, decimal amount, int? tripId, string? idem, CancellationToken ct)
    {
        // رقم العملية (قرار المالك ٣١ ديسمبر): لا سداد مكرَّر بنفس الضغطة.
        var idemSvc = new CodeBus.Core.Services.IdempotencyService(_db);
        if (!await idemSvc.TryReserveAsync(idem, "settle", ct))
        {
            TempData["Error"] = "هذه العملية سُجّلت بالفعل — لم يُسجَّل سداد ثانٍ.";
            return tripId is null ? RedirectToAction(nameof(Search)) : RedirectToAction("Details", "Trips", new { id = tripId });
        }
        var result = await _booking.SettleAsync(User.ToActor(Machine.Describe(HttpContext)), id, amount, null, ct);
        if (!result.Succeeded) await idemSvc.ReleaseAsync(idem, "settle", ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم سداد {Fmt.Money(amount)} — المتبقي {Fmt.Money(result.Value!.DueAmount)}."
            : result.Error;
        return tripId is null
            ? RedirectToAction(nameof(Search))
            : RedirectToAction("Details", "Trips", new { id = tripId });
    }

    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Pdf(int id, string? size = null, CancellationToken ct = default)
    {
        var ticket = await _booking.FindTicketAsync(id, ct);
        if (ticket is null) return NotFound();
        // لا يُطبع PDF تذكرة ليست للموظف.
        var whoPdf = User.ToActor(Machine.Describe(HttpContext));
        if (whoPdf.Role is not (Role.Owner or Role.Manager or Role.Trainer or Role.Accountant) && ticket.IssuedByUserId != whoPdf.UserId)
            return RedirectToAction("Denied", "Account", new { ReturnUrl = "/Tickets/Pdf/" + id });

        var details = await _trips.GetDetailsAsync(ticket.TripId, User.ToActor(Machine.Describe(HttpContext)), ct);
        if (details is null) return NotFound();

        var brand = await _settings.BrandAsync(ct);
        var boardStation = ticket.BoardStationId is null ? null
            : await _db.Stations.AsNoTracking().Where(st => st.Id == ticket.BoardStationId)
                .Select(st => new { st.Name, st.MapUrl }).FirstOrDefaultAsync(ct);
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.Ticket(ticket, details.Trip, brand.Company, brand.Phone,
            boardStation?.Name, CustomerService.NormalizeMapUrl(boardStation?.MapUrl), size);
        // طلب المالك ٢٦ ديسمبر: اسم الملف باسم الراكب وتاريخ الرحلة، ورقم التذكرة في الآخر للتمييز.
        var depDate = details.Trip.DepartureAtUtc.ToString("yyyy-MM-dd");
        var rawName = (ticket.PassengerName ?? "").Trim() + " - " + depDate + " - " + ticket.TicketNumber;
        var safeName = System.Text.RegularExpressions.Regex.Replace(rawName, "[\\\\/:*?\"<>|\\p{Cc}]+", "-").Trim(' ', '-');
        if (string.IsNullOrWhiteSpace(safeName)) safeName = ticket.TicketNumber;
        // اسم الملف العربي يحتاج ترميز RFC 5987 وإلا نزّله كروم باسم download.
        var cd = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment");
        cd.SetHttpFileName(safeName + ".pdf");
        Response.Headers.ContentDisposition = cd.ToString();
        return File(bytes, "application/pdf");
    }

    /// <summary>رحلة في نافذة «حجز جديد» (القديمة: bookNow).</summary>
    public sealed record BookTrip(int Id, string Title, DateTime DepartureUtc, decimal Price, int Seats, int Sold);

    /// <summary>الشاشة العامة «الكراسي والتذاكر»: تفتح على مجموعة المستخدم (الصعيد أو القاهرة).</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Index(string? group, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var g = string.IsNullOrWhiteSpace(group) ? await DefaultGroupAsync(actor, ct) : group!.Trim().ToLowerInvariant();
        return RedirectToAction(nameof(Search), new { group = g });
    }

    private async Task<string> DefaultGroupAsync(Actor actor, CancellationToken ct)
    {
        if (actor.OfficeId is int oid)
        {
            var g = await _db.Offices.AsNoTracking().Where(o => o.Id == oid).Select(o => o.Group).FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(g)) return g!.Trim().ToLowerInvariant() == "cairo" ? "cairo" : "said";
        }
        return "said";
    }

    /// <summary>شاشة «كراسي وتذاكر الصعيد/القاهرة» — بيع التذاكر وخريطة المقاعد وكشف الحجوزات مع مؤشرات اليوم.</summary>
    [RequireCapability(Capability.ViewTickets)]
    /// <summary>البند ٢٠ (طلب المالك ٢٦ ديسمبر): آخر حجزين لنفس رقم الهاتف، لملء النموذج بضغطة.</summary>
    [HttpGet]
    public async Task<IActionResult> RecentByPhone(string? phone, int? tripId, CancellationToken ct = default)
    {
        var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length < 8) return Json(Array.Empty<object>());
        var tail = digits.Length > 9 ? digits[^9..] : digits;
        var rows = await _db.Tickets.AsNoTracking()
            .Where(t => t.PassengerPhone != null && t.PassengerPhone.Replace(" ", "").Contains(tail))
            .OrderByDescending(t => t.Id)
            .Take(2)
            .Select(t => new
            {
                id = t.Id,
                name = t.PassengerName,
                phone = t.PassengerPhone,
                seat = t.SeatNumber,
                status = t.Status.ToString(),
                tripId = t.TripId,
                line = t.Trip != null ? t.Trip.LineName : "",
                departure = t.Trip != null ? t.Trip.DepartureAtUtc : (DateTime?)null,
                sameTrip = tripId != null && t.TripId == tripId && t.Status == CodeBus.Core.Domain.TicketStatus.Issued
            })
            .ToListAsync(ct);
        return Json(rows);
    }

    /// <summary>
    /// بطاقة «العميل الذي أمامك» (أمر المالك ٢٨ ديسمبر): بحث بالرقم أو الاسم في شاشة البيع،
    /// فتُعرض بطاقة واحدة: الاسم، والمتأخرات عليه، وآخر ثلاث رحلات، وإجمالي ما دفعه.
    /// لا تُخترع أرقام: كلها مجاميع من تذاكره المسجَّلة، وإن لم يكن له سجل تُقال الحقيقة.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> CustomerCard(string? q, CancellationToken ct = default)
    {
        var term = (q ?? "").Trim();
        var digits = new string(term.Where(char.IsDigit).ToArray());
        var byPhone = digits.Length >= 8;
        if (!byPhone && term.Length < 3) return Json(new { found = false });

        var tail = digits.Length > 9 ? digits[^9..] : digits;
        var query = _db.Tickets.AsNoTracking().Where(t => t.Status == CodeBus.Core.Domain.TicketStatus.Issued);
        if (byPhone)
            query = query.Where(t => t.PassengerPhone != null && t.PassengerPhone.Replace(" ", "").Contains(tail));
        else
            query = query.Where(t => t.PassengerName != null && t.PassengerName.Contains(term));

        var tickets = await query
            .OrderByDescending(t => t.Id).Take(60)
            .Select(t => new
            {
                number = t.TicketNumber, name = t.PassengerName, phone = t.PassengerPhone,
                seat = t.SeatNumber, price = t.Price, discount = t.Discount, paid = t.PaidAmount, bags = t.BagAmount,
                departure = t.Trip != null ? t.Trip.DepartureAtUtc : (DateTime?)null,
                line = t.Trip != null ? t.Trip.LineName : ""
            })
            .ToListAsync(ct);
        if (tickets.Count == 0) return Json(new { found = false });

        var last = tickets[0];
        var customer = await _db.Customers.AsNoTracking()
            .Where(c => c.Phone != null && c.Phone.Replace(" ", "").Contains(tail))
            .Select(c => new { c.FullName, c.StationName })
            .FirstOrDefaultAsync(ct);

        // «الرصيد» في الطلب: رصيد محفظة الراكب إن كانت له محفظة — يُقرأ من المحفظة لا يُخترع.
        decimal? walletBalance = null;
        if (!string.IsNullOrWhiteSpace(last.phone))
        {
            var walletSvc = new WalletService(_db, new AuditService(_db, _clock), _clock);
            var wallet = await walletSvc.FindAsync(last.phone, ct);
            if (wallet is not null) walletBalance = await walletSvc.BalanceAsync(wallet.Id, ct);
        }

        return Json(new
        {
            found = true,
            name = customer?.FullName ?? last.name,
            phone = last.phone,
            station = customer?.StationName,
            wallet = walletBalance,
            totalPaid = tickets.Sum(t => t.paid),
            due = tickets.Sum(t => t.price - t.discount + t.bags - t.paid),
            ticketsCount = tickets.Count,
            trips = tickets.Take(3).Select(t => new { t.number, t.line, t.seat, t.departure, t.paid })
        });
    }

    /// <summary>
    /// «له حجز بالفعل» (أمر المالك ٢٨ ديسمبر): حجوزات سارية لنفس الرقم على نفس الرحلة،
    /// برقم التذكرة والمقعد والحالة — التنبيه يعرضها ولا يمنع البيع، لكنه يحتاج تأكيدًا صريحًا من الموظف.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> DuplicateBooking(string? phone, int? tripId, CancellationToken ct = default)
    {
        var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length < 8 || tripId is null) return Json(new { found = false, items = Array.Empty<object>() });
        var tail = digits.Length > 9 ? digits[^9..] : digits;
        var rows = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.PassengerPhone != null
                        && t.PassengerPhone.Replace(" ", "").Contains(tail)
                        && (t.Status == CodeBus.Core.Domain.TicketStatus.Issued || t.Status == CodeBus.Core.Domain.TicketStatus.PendingReview))
            .OrderBy(t => t.Id)
            .Select(t => new
            {
                id = t.Id,
                number = t.TicketNumber,
                name = t.PassengerName,
                seat = t.SeatNumber,
                status = t.Status.ToString(),
                statusAr = t.Status == CodeBus.Core.Domain.TicketStatus.Issued ? "مؤكد" : "غير مؤكد (بانتظار المراجعة)",
                departure = t.Trip != null ? t.Trip.DepartureAtUtc : (DateTime?)null
            })
            .ToListAsync(ct);
        return Json(new { found = rows.Count > 0, items = rows });
    }

    public async Task<IActionResult> Search(string? q, int? officeId, string? group, string? status, string? date, string? bkDate, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (string.IsNullOrWhiteSpace(group)) group = await DefaultGroupAsync(actor, ct);
        group = group!.Trim().ToLowerInvariant() == "cairo" ? "cairo" : "said";
        ViewData["SeesBothGroups"] = actor.Role is Role.Owner or Role.Manager or Role.Trainer or Role.Accountant;
        var rows = await _booking.FindTicketsAsync(q, officeId, 200, ct, group);
        // موظف الحجز يرى تذاكره هو فقط (حسب من أصدرها)؛ المالك والمدير والمحاسب يرون الكل.
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer or Role.Accountant))
            rows = rows.Where(r => r.Ticket.IssuedByUserId == actor.UserId).ToList();
        IEnumerable<CodeBus.Core.Services.BookingService.TicketRow> list = rows;
        var filter = (status ?? "active").Trim();
        list = filter switch
        {
            "all" => list,
            "cancelled" => list.Where(r => r.Ticket.Status == TicketStatus.Cancelled),
            "due" => list.Where(r => r.Ticket.Status != TicketStatus.Cancelled && r.Ticket.PaidAmount < r.Ticket.Price),
            _ => list.Where(r => r.Ticket.Status != TicketStatus.Cancelled)
        };
        if (!string.IsNullOrWhiteSpace(date) && DateTime.TryParseExact(date!.Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
        {
            list = list.Where(r => Fmt.ToCairo(r.TripDepartureAtUtc).Date == day.Date);
        }
        var todayLocal = Fmt.ToCairo(DateTime.UtcNow).Date;
        var startUtc = Fmt.FromCairo(todayLocal);
        var indicators = await _booking.IndicatorsAsync(group, startUtc, startUtc.AddDays(1), ct);
        ViewData["Query"] = q;
        ViewData["OfficeId"] = officeId;
        ViewData["Group"] = group;
        ViewData["Status"] = filter;
        ViewData["Date"] = date;
        ViewData["Indicators"] = indicators;
        // «حجز متكرر»: نفس رقم الهاتف حجز أكثر من مرة في حجوزات مختلفة (القديمة: x.repeat).
        // أمر المالك ٢٦ ديسمبر: لا تظهر الشارة على تذكرتي ذهاب وعودة لأنهما حجز واحد (نفس المجموعة).
        var repeatPhones = rows.Where(r => !string.IsNullOrWhiteSpace(r.Ticket.PassengerPhone))
            .GroupBy(r => r.Ticket.PassengerPhone!.Trim())
            .Where(g => g.Select(r => string.IsNullOrWhiteSpace(r.Ticket.Group) ? "T" + r.Ticket.Id : r.Ticket.Group!)
                          .Distinct().Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        ViewData["RepeatPhones"] = repeatPhones;
        // أمر المالك ١ يناير: شارة «بانتظار دفع» للتذاكر التي أُرسل لها رابط دفع ولم يُحسم بعد.
        var ids = list.Select(r => r.Ticket.Id).ToList();
        var payPending = ids.Count == 0
            ? new HashSet<int>()
            : (await _db.PaymentLinks.AsNoTracking()
                .Where(l => ids.Contains(l.TicketId) && l.ClaimedAtUtc != null && l.ConfirmedAtUtc == null && l.RejectedAtUtc == null)
                .Select(l => l.TicketId).Distinct().ToListAsync(ct)).ToHashSet();
        var linkSent = ids.Count == 0
            ? new HashSet<int>()
            : (await _db.PaymentLinks.AsNoTracking()
                .Where(l => ids.Contains(l.TicketId) && l.ConfirmedAtUtc == null && l.RejectedAtUtc == null)
                .Select(l => l.TicketId).Distinct().ToListAsync(ct)).ToHashSet();
        ViewData["PayPendingIds"] = payPending;
        ViewData["LinkSentIds"] = linkSent;
        ViewData["RefreshedAt"] = DateTime.UtcNow;

        // نافذة «حجز جديد» (القديمة: bookNow): رحلات اليوم المختار في هذه المجموعة مرتبة بالوقت.
        var bkDay = todayLocal;
        if (!string.IsNullOrWhiteSpace(bkDate) && DateTime.TryParseExact(bkDate!.Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var bkd))
            bkDay = bkd.Date;
        var bkStart = Fmt.FromCairo(bkDay);
        var bkEnd = bkStart.AddDays(1);
        // أمر المالك ١ يناير: نافذة «حجز جديد» للبيع المكتبي تعرض **كل** رحلات اليوم/الغد
        // بغض النظر عن حالة «الحجز العام» (تلك تخص الحجز الإلكتروني وحده) وبلا فلتر مجموعة،
        // لأن الفلتر القديم كان يقارن مجموعة المكتب فقط فتخرج النافذة فارغة مع وجود رحلات.
        var bkRows = await (from trip in _db.Trips.AsNoTracking()
                            where trip.Status != TripStatus.Cancelled
                                  && trip.DepartureAtUtc >= bkStart && trip.DepartureAtUtc < bkEnd
                            orderby trip.DepartureAtUtc
                            select new BookTrip(trip.Id, trip.LineName, trip.DepartureAtUtc, trip.TicketPrice, trip.SeatCapacity,
                                _db.Tickets.Count(t => t.TripId == trip.Id && t.Status != TicketStatus.Cancelled)))
                     .ToListAsync(ct);
        ViewData["BookDate"] = bkDay.ToString("yyyy-MM-dd");
        ViewData["BookTrips"] = bkRows;
        ViewData["BookToday"] = todayLocal.ToString("yyyy-MM-dd");
        ViewData["BookTomorrow"] = todayLocal.AddDays(1).ToString("yyyy-MM-dd");
        return View(list.ToList());
    }

    /// <summary>تعديل بيانات الراكب في تذكرة سارية.</summary>
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct = default)
    {
        var ticket = await _booking.FindTicketAsync(id, ct);
        if (ticket is null) return NotFound();
        ViewData["Ticket"] = ticket;
        await FillEditListsAsync(ticket, ct);
        return View(ticket);
    }

    /// <summary>قوائم شاشة التعديل: المقاعد المتاحة في الرحلة والمحطات المسموحة.</summary>
    private async Task FillEditListsAsync(CodeBus.Core.Domain.Ticket ticket, CancellationToken ct)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        var taken = await _db.SeatAllocations.AsNoTracking().Where(a => a.TripId == ticket.TripId).Select(a => a.SeatNumber).ToListAsync(ct);
        var capacity = trip?.SeatCapacity ?? 0;
        var free = Enumerable.Range(1, Math.Max(0, capacity)).Where(n => !taken.Contains(n) || n == ticket.SeatNumber).ToList();
        ViewData["FreeSeats"] = free;
        // ترتيب قوائم المحطات بترتيب خط السير (أمر المالك ٢٤ ديسمبر) — بالاتجاه الذي تسير فيه الرحلة.
        var cairoToSaid = StationOrdering.IsCairoToSaid(trip?.OriginCity, trip?.DestinationCity);
        var stations = StationOrdering.Load(_db, cairoToSaid);
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Group }).ToListAsync(ct);
        var byOffice = offices.ToDictionary(o => o.Id, o => (o.Group ?? string.Empty).Trim().ToLowerInvariant());
        var groups = new Dictionary<int, string>();
        foreach (var st in stations)
            groups[st.Id] = st.OfficeId is not null && byOffice.TryGetValue(st.OfficeId.Value, out var g) ? g : string.Empty;
        ViewData["StationGroups"] = groups;
        ViewData["BoardStations"] = trip is null ? stations : await StationOptionsForAsync(trip.BoardStationsJson, stations, ct);
        ViewData["AlightStations"] = trip is null ? stations : await StationOptionsForAsync(trip.AlightStationsJson, stations, ct);
        ViewData["CanEditMoney"] = Permissions.Has(User.ToActor(Machine.Describe(HttpContext)).Role, Capability.ViewTreasury);
        // صفحة تعديل الحجز كاملًا: كل تذاكر المجموعة (تُستخدم أيضًا عند عرض الصفحة بعد خطأ حفظ).
        var gkey = ticket.Group ?? ticket.TicketNumber;
        ViewData["GroupEditTickets"] = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == gkey)
            .OrderBy(t => t.SeatNumber)
            .ToListAsync(ct);
        // عدد التذاكر ومقاعد الحجز كما هي على التذكرة، لعرضهما في شاشة التعديل بنفس شكل شاشة البيع.
        var key = ticket.Group ?? ticket.TicketNumber;
        var groupSeats = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == key && t.Status == CodeBus.Core.Domain.TicketStatus.Issued)
            .Select(t => t.SeatNumber).OrderBy(n => n).ToListAsync(ct);
        if (groupSeats.Count == 0) groupSeats.Add(ticket.SeatNumber);
        ViewData["GroupCount"] = groupSeats.Count;
        // تعديل الحجز كاملًا في صفحة واحدة (طلب المالك 23 ديسمبر، بعد أن كان تعديل تذكرة واحدة).
        ViewData["GroupEditTickets"] = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == key)
            .OrderBy(t => t.SeatNumber)
            .ToListAsync(ct);
        // كل تذاكر الحجز معروضة كملخّص أعلى الصفحة.
        ViewData["GroupTickets"] = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == key)
            .OrderBy(t => t.SeatNumber)
            .Select(t => new CodeBus.Core.Services.BookingService.GroupTicketRow(
                t.Id, t.SeatNumber, t.PassengerName ?? "", t.Status == CodeBus.Core.Domain.TicketStatus.Issued, t.PaidAmount))
            .ToListAsync(ct);
        ViewData["GroupSeats"] = "\u2066" + string.Join("، ", groupSeats) + "\u2069";
        // مقاعد «+ إضافة مقعد للحجز»: المتاح في الرحلة بعد استبعاد مقاعد هذا الحجز نفسه.
        ViewData["AddSeatChoices"] = free.Where(n => !groupSeats.Contains(n)).ToList();
    }

    private Task<IReadOnlyList<CodeBus.Core.Domain.Station>> StationOptionsForAsync(string? json, IReadOnlyList<CodeBus.Core.Domain.Station> all, CancellationToken ct)
    {
        var ids = CodeBus.Core.Services.TripService.StationIdsOf(json);
        IReadOnlyList<CodeBus.Core.Domain.Station> list = ids.Count == 0 ? all : all.Where(x => ids.Contains(x.Id)).ToList();
        return Task.FromResult(list);
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, string? passengerName, string? passengerPhone, int? seatNumber,
        int? boardStationId, int? alightStationId, string? note, decimal? price, decimal? paid, string? payMethod,
        decimal? paidCash, decimal? paidWallet, decimal? paidInsta, decimal? paidSub, string? boardingTime,
        int? bags, List<CodeBus.Core.Services.TicketEditRow>? rows, List<int>? seatTicketIds, List<int>? seatNumbers,
        List<string>? seatNames, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        OperationResult result;
        if (rows is { Count: > 0 })
        {
            // توافق خلفي: سطور جاهزة.
            result = await _booking.UpdateGroupAsync(id, rows, actor, ct);
        }
        else if (seatTicketIds is { Count: > 0 })
        {
            // صفحة التعديل بشكل شاشة البيع: بيانات واحدة للحجز كله. المال لا يُرسل إلا إن تغيّر إجماليه،
            // فتبقى توزيعة كل مقعد (وطريقته) كما هي عند تعديل اسم أو وقت أو مقعد.
            var group = await _db.Tickets.AsNoTracking().Where(t => seatTicketIds.Contains(t.Id))
                .OrderBy(t => t.SeatNumber).ToListAsync(ct);
            var ordered = seatTicketIds.Select(id => group.FirstOrDefault(g => g.Id == id)).Where(g => g is not null).Select(g => g!).ToList();
            var rowsBuilt = CodeBus.Core.Services.BookingService.BuildGroupRows(ordered, new CodeBus.Core.Services.BookingService.TicketGroupEditInput
            {
                PassengerName = passengerName,
                PassengerPhone = passengerPhone,
                BoardStationId = boardStationId,
                AlightStationId = alightStationId,
                BoardingTime = boardingTime,
                Price = price,
                Note = note,
                Bags = bags,
                SeatNumbers = seatNumbers,
                SeatNames = seatNames,
                PaidCash = paidCash,
                PaidWallet = paidWallet,
                PaidInsta = paidInsta
            });
            result = await _booking.UpdateGroupAsync(id, rowsBuilt, actor, ct);
        }
        else
        {
            // توافق خلفي: حفظ تذكرة واحدة بنفس الحقول القديمة.
            result = await _booking.UpdateTicketAsync(id, passengerName, passengerPhone, seatNumber, boardStationId,
                alightStationId, note, price, paid, payMethod, actor, ct,
                paidCash, paidWallet, paidInsta, paidSub, boardingTime, bags);
        }
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error);
            var ticket = await _booking.FindTicketAsync(id, ct);
            if (ticket is null) return NotFound();
            ViewData["Ticket"] = ticket;
            await FillEditListsAsync(ticket, ct);
            return View(ticket);
        }
        TempData["Success"] = rows is { Count: > 1 }
            ? $"تم تحديث بيانات {Fmt.Int(rows.Count)} مقاعد في الحجز مرة واحدة."
            : "تم تحديث بيانات الراكب.";
        return RedirectToAction(nameof(Search), new { q = (await _booking.FindTicketAsync(id, ct))?.TicketNumber });
    }

    /// <summary>يُرجع الحروف اللاتينية من الاسم (بلا أرقام أو رموز زائدة)؛ وإن لم توجد يعيد الاسم كما هو.</summary>
    private static string LatinOnly(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return name;
        var latin = new string(name.Where(ch => ch < 128).ToArray());
        latin = System.Text.RegularExpressions.Regex.Replace(latin, "[^A-Za-z .'-]", " ");
        latin = System.Text.RegularExpressions.Regex.Replace(latin, "\\s+", " ").Trim(' ', '.', '-', '\'');
        return latin.Length >= 2 ? latin : name.Trim();
    }

    /// <summary>عرض التذكرة: بياناتها ورمز QR وأزرار الطباعة والإلغاء — كما في القديمة (ticketView).</summary>
    [RequireCapability(Capability.BookTicket)]
    /// <summary>تكتات الشنط: كل شنطة على رحلة — من بيانات التذاكر نفسها (BagCount/BagAmount)، قراءة فقط.</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Bags(int tripId, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return NotFound();

        var q = _db.Tickets.AsNoTracking().Where(t => t.TripId == tripId && t.Status != TicketStatus.Cancelled && t.BagCount > 0);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(t => t.OfficeId == oid);
        var tickets = await q.OrderBy(t => t.SeatNumber).ToListAsync(ct);
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToListAsync(ct);

        return View(new CodeBus.Web.Models.BagsViewModel
        {
            TripId = trip.Id,
            LineName = trip.LineName,
            DepartureAtUtc = trip.DepartureAtUtc,
            Rows = tickets.Select(t => new CodeBus.Web.Models.BagsViewModel.BagLine(
                t.Id, t.TicketNumber, t.SeatNumber, t.PassengerName, t.BagCount, t.BagAmount,
                string.IsNullOrWhiteSpace(t.PayMethod) ? "cash" : t.PayMethod!,
                offices.FirstOrDefault(o => o.Id == t.OfficeId)?.Name ?? "—")).ToList()
        });
    }

    /// <summary>
    /// البند ٨٠ — رابط دفع للحجز التليفوني: الموظف يحجز للعميل ويُنشئ رابطًا يدفع منه.
    /// يُنشئ الرابط ويرجع لصفحة التذكرة مع الرابط جاهزًا للإرسال على واتساب.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PayLink(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var clock = HttpContext.RequestServices.GetRequiredService<IAppClock>();
        var audit = HttpContext.RequestServices.GetRequiredService<AuditService>();
        var r = await new PaymentLinkService(_db, clock, audit).CreateForTicketAsync(actor, id, 48, ct);
        if (!r.Succeeded)
        {
            TempData["Error"] = r.Error;
            return RedirectToAction(nameof(View), new { id });
        }
        TempData["PayLinkUrl"] = $"{Request.Scheme}://{Request.Host}/pl/{r.Value!.Token}";
        TempData["Success"] = $"رابط الدفع جاهز للمبلغ {CodeBus.Core.Services.Fmt.Money(r.Value.Amount)} — صالح ٤٨ ساعة.";
        return RedirectToAction(nameof(View), new { id });
    }

    public async Task<IActionResult> View(int id, string? size = null, CancellationToken ct = default)
    {
        // أمر المالك ١٢:٤٠ — أرقام العميل وكود الدفع يظهران في شاشة التذكرة أيضًا.
        ViewData["PayLink"] = await _db.PaymentLinks.AsNoTracking()
            .Where(l => l.TicketId == id).OrderByDescending(l => l.Id).FirstOrDefaultAsync(ct);
        var ticket = await _booking.FindTicketAsync(id, ct);
        if (ticket is null) return NotFound();
        // منع فتح تذكرة ليست له بمسار مباشر بالمعرّف — بقاعدة موحّدة مع البحث في الماسح
        // (عطل ٢٦ ديسمبر: المشرف يُرفض على تذكرة رحلة مسندة إليه).
        var who = User.ToActor(Machine.Describe(HttpContext));
        if (!await CodeBus.Core.Services.TicketAccessService.CanOpenAsync(_db, who, id, ct))
            return RedirectToAction("Denied", "Account", new { ReturnUrl = "/Tickets/View/" + id });

        var officeName = await _db.Offices.AsNoTracking()
            .Where(o => o.Id == ticket.OfficeId).Select(o => o.Name).FirstOrDefaultAsync(ct) ?? "—";
        // «بواسطة» على التذكرة: بائع بلا مكتب مرتبط (مالك/مدير) يُكتب «المدير»، والموظف يُكتب اسم مكتبه كما هو.
        var issuer = await _db.Users.AsNoTracking()
            .Where(u => u.Id == ticket.IssuedByUserId)
            .Select(u => new { u.Role, u.OfficeId, u.FullName, u.UserName }).FirstOrDefaultAsync(ct);
        // «بواسطة»: بائع بلا مكتب مرتبط (مالك/مدير) يُكتب اسمه كما في حسابه، والموظف يُكتب اسم مكتبه كما هو.
        var issuerName = (issuer?.FullName ?? string.Empty).Trim();
        if (issuerName.Length == 0) issuerName = (issuer?.UserName ?? string.Empty).Trim();
        // الاسم على التذكرة بحروف لاتينية كما في الحساب: تُؤخذ الحروف اللاتينية من الاسم المخزَّن،
        // وإن كان الاسم عربيًا فقط يبقى كما هو (لا نُترجم الأسماء تخمينًا).
        issuerName = LatinOnly(issuerName);
        var byName = issuer is not null && issuer.Role is Role.Owner or Role.Manager or Role.Trainer && issuer.OfficeId is null && issuerName.Length > 0
            ? issuerName
            : officeName;
        var stationIds = new[] { ticket.BoardStationId ?? 0, ticket.AlightStationId ?? 0 }.Where(x => x > 0).ToArray();
        var stations = stationIds.Length == 0
            ? new List<CodeBus.Core.Domain.Station>()
            : await _db.Stations.AsNoTracking().Where(st => stationIds.Contains(st.Id)).ToListAsync(ct);
        string StName(int? sid) => sid is null ? "—" : (stations.FirstOrDefault(st => st.Id == sid)?.Name ?? "—");

        var groupKey = ticket.Group ?? ticket.TicketNumber;
        var groupTickets = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == groupKey && t.Status == TicketStatus.Issued)
            .Select(t => new { t.Price, t.PaidAmount, t.SeatNumber, t.BagAmount }).ToListAsync(ct);
        var count = Math.Max(1, groupTickets.Count);
        // عزل LTR (LRI…PDI) حول قائمة المقاعد: بدونه يقرأ العربي «4، 3» بدل «3، 4».
        var seatsLabel = groupTickets.Count > 0
            ? "\u2066" + string.Join("، ", groupTickets.Select(x => x.SeatNumber).OrderBy(n => n)) + "\u2069"
            : "\u2066" + ticket.SeatNumber + "\u2069";
        // الإجمالي = السعر + مبلغ الشنط (طلب المالك 23 ديسمبر: مبلغ الشنط يظهر في الحساب).
        var price = groupTickets.Count > 0 ? groupTickets.Sum(t => t.Price) : ticket.Price;
        price += groupTickets.Count > 0 ? groupTickets.Sum(t => t.BagAmount) : ticket.BagAmount;
        var paid = groupTickets.Count > 0 ? groupTickets.Sum(t => t.PaidAmount) : ticket.PaidAmount;

        ViewData["Ticket"] = ticket;
        return View(new TicketScreenViewModel
        {
            Ticket = ticket,
            Trip = ticket.Trip,
            OfficeName = officeName,
            ByName = byName,
            BoardStationName = StName(ticket.BoardStationId),
            AlightStationName = StName(ticket.AlightStationId),
            BoardMapUrl = ticket.BoardStationId is null ? null
                : CustomerService.NormalizeMapUrl(stations.FirstOrDefault(st => st.Id == ticket.BoardStationId)?.MapUrl),
            GroupCount = count,
            GroupSeats = seatsLabel,
            GroupPrice = price,
            GroupPaid = paid,
            Size = string.IsNullOrWhiteSpace(size) ? "a4" : size!
        });
    }

    /// <summary>QR لرابط موقع محطة الصعود — يُرفض أي رابط غير http/https.</summary>
    [RequireCapability(Capability.ViewTickets)]
    [HttpGet]
    public IActionResult QrUrl(string? u)
    {
        var url = CustomerService.NormalizeMapUrl(u);
        if (url is null) return BadRequest();
        return File(CodeBus.Web.Pdf.CodeBusPdf.QrPng(url), "image/png");
    }

    /// <summary>شعار التذكرة — يُقدَّم من الخادم لأن ملفات PNG الساكنة محجوبة على الاستضافة.</summary>
    [AllowAnonymous]
    [HttpGet]
    public IActionResult Logo()
    {
        var webRoot = _env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var path = Path.Combine(webRoot, "img", "logo.png");
        if (!System.IO.File.Exists(path)) return NotFound();
        return PhysicalFile(path, "image/png");
    }

    /// <summary>صورة QR للتذكرة (PNG) — تُستخدم في قالب الطباعة، وتحتوي كود التذكرة نفسه.</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Qr(int id, CancellationToken ct = default)
    {
        var ticket = await _booking.FindTicketAsync(id, ct);
        if (ticket is null) return NotFound();

        // طلب المالك ٢٦ ديسمبر: رمز QR يحمل رابط صفحة خدمة الراكب، فتفتحه كاميرا الهاتف مباشرة.
        var review = await new ReviewService(_db, _clock).EnsureForTicketAsync(ticket.Id, ct);
        var url = $"{Request.Scheme}://{Request.Host}/Review/{review.Token}";
        var png = CodeBus.Web.Pdf.CodeBusPdf.QrPng(url);
        Response.Headers["Cache-Control"] = "private, max-age=3600";
        return File(png, "image/png");
    }

    /// <summary>رمز QR لتقييم الرحلة (قرار المالك ٢٥ ديسمبر): يفتح صفحة التقييم العامة بلا تسجيل دخول.</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> QrReview(int id, CancellationToken ct = default)
    {
        var ticket = await _booking.FindTicketAsync(id, ct);
        if (ticket is null) return NotFound();
        var review = await new ReviewService(_db, _clock).EnsureForTicketAsync(ticket.Id, ct);
        var url = $"{Request.Scheme}://{Request.Host}/Review/{review.Token}";
        var png = CodeBus.Web.Pdf.CodeBusPdf.QrPng(url);
        Response.Headers["Cache-Control"] = "private, max-age=3600";
        return File(png, "image/png");
    }

    /// <summary>
    /// وسم التذكرة «طُبعت» (قرار المالك ٣١ ديسمبر): يُنادى من صفحة الطباعة بعد إغلاق نافذة الطباعة.
    /// الحفظ يسبق الطباعة دائمًا؛ هذه العلامة تقول إن الورقة خرجت، ومن لم تُطبع تظهر له شارة وزر إعادة.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> MarkPrinted(int id, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null) return NotFound();
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!actor.CanAccessOffice(ticket.OfficeId)) return Forbid();
        var now = _clock.UtcNow;
        ticket.PrintedAtUtc ??= now;
        ticket.PrintCount += 1;
        await _db.SaveChangesAsync(ct);
        new AuditService(_db, _clock).Log(actor, "طباعة تذكرة", "Ticket", id.ToString(),
            $"{ticket.TicketNumber} — طبعة رقم {ticket.PrintCount} في {Fmt.DateTime12(now)}");
        await _db.SaveChangesAsync(ct);
        return Json(new { ok = true, printed = ticket.PrintCount });
    }

    /// <summary>عرض التذكرة للطباعة: قالب حراري ٨٠ مم أو قالب A4.</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Print(int id, string format = "80mm", CancellationToken ct = default)
    {
        var ticket = await _booking.FindTicketAsync(id, ct);
        if (ticket is null) return NotFound();

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var details = await _trips.GetDetailsAsync(ticket.TripId, actor, ct);
        if (details is null) return NotFound();

        // طلب المالك ٢٦ ديسمبر: ٥٨ و٥٠ كانا يُحوَّلان إلى ٨٠ قبل الوصول إلى القالب. صار كل مقاس يمرّ كما هو.
        var fmt = (format ?? "80mm").Trim().ToLowerInvariant();
        ViewData["Format"] = fmt == "a4" ? "a4" : fmt == "58mm" ? "58mm" : fmt == "50mm" ? "50mm" : "80mm";
        var brand = await _settings.BrandAsync(ct);
        ViewData["Company"] = brand.Company;
        ViewData["Phone"] = brand.Phone;
        // محطتا الصعود والنزول كما في تذكرة القديمة (boardSel/alOptsHtml)
        var stIds = new[] { ticket.BoardStationId ?? 0, ticket.AlightStationId ?? 0 };
        var st = await _db.Stations.AsNoTracking().Where(x => stIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Name, x.MapUrl }).ToListAsync(ct);
        var boardSt = st.FirstOrDefault(x => x.Id == ticket.BoardStationId);
        ViewData["BoardName"] = boardSt?.Name;
        ViewData["BoardMapUrl"] = CustomerService.NormalizeMapUrl(boardSt?.MapUrl);
        ViewData["AlightName"] = st.FirstOrDefault(x => x.Id == ticket.AlightStationId)?.Name;
        // المقاعد في نفس المجموعة (القديمة: groupSeats/seatsLabel)
        if (!string.IsNullOrEmpty(ticket.Group))
        {
            var g = await _db.Tickets.AsNoTracking()
                .Where(t => t.Group == ticket.Group && t.Status == TicketStatus.Issued)
                .Select(t => new { t.SeatNumber, t.Discount, t.Price, t.PaidAmount, t.BagAmount }).ToListAsync(ct);
            ViewData["GroupSeats"] = string.Join("، ", g.OrderBy(n => n.SeatNumber).Select(n => n.SeatNumber));
            ViewData["GroupCount"] = g.Count;
            // الخصم الحقيقي للمجموعة = مجموع خصومات تذاكرها فعلًا (لا ضرب تقريبي) — بند المالك ٥.
            ViewData["GroupDiscountTotal"] = g.Sum(x => x.Discount);
            ViewData["GroupPriceTotal"] = g.Sum(x => x.Price);
            ViewData["GroupBagTotal"] = g.Sum(x => x.BagAmount);
        }
        return View(new TicketPrintViewModel { Ticket = ticket, Trip = details.Trip });
    }

    /// <summary>
    /// «+ إضافة مقعد للحجز» من شاشة تعديل التذكرة (طلب المالك ٢٤ ديسمبر): المقعد يُضاف إلى نفس الحجز
    /// (نفس المجموعة ونفس الدَين)، بمدفوعه وحده يُقيَّد في الخزينة، ويعود إلى نفس الشاشة بالأرقام المحدَّثة.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddSeat(int id, int seatNumber, string? passengerName, string? passengerPhone,
        int? boardStationId, int? alightStationId, decimal? price, decimal? paidCash, decimal? paidWallet,
        decimal? paidInsta, decimal? paidSub, string? boardingTime, CancellationToken ct = default)
    {
        // تعليق البيع (أمر main ١ يناير): أي مسار يُصدر تذكرة يجب أن يفحص الإيقاف — ومنه «إضافة مقعد للحجز».
        if (await _settings.IsSalesHoldAsync(ct))
        {
            TempData["Error"] = "البيع موقوف من الإدارة حاليًا، ولا يمكن إصدار تذاكر جديدة حتى يُرفع الإيقاف من الإعدادات.";
            return RedirectToAction(nameof(Edit), new { id });
        }
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var input = new CodeBus.Core.Services.BookingService.AddSeatInput
        {
            SeatNumber = seatNumber,
            PassengerName = passengerName,
            PassengerPhone = passengerPhone,
            BoardStationId = boardStationId,
            AlightStationId = alightStationId,
            BoardingTime = boardingTime,
            Price = price,
            PaidCash = paidCash,
            PaidWallet = paidWallet,
            PaidInsta = paidInsta,
            PaidSub = paidSub
        };
        var result = await _booking.AddSeatToBookingAsync(id, input, actor, ct);
        if (result.Succeeded && result.Value is not null)
        {
            var t = result.Value;
            TempData["Success"] = $"أُضيف المقعد {t.SeatNumber} إلى الحجز — تذكرة {t.TicketNumber}"
                + $" — المدفوع {Fmt.Money(t.PaidAmount)} — متبقٍ على المقعد {Fmt.Money(t.DueAmount)}.";
        }
        else
        {
            TempData["Error"] = result.Error;
        }
        return RedirectToAction(nameof(Edit), new { id });
    }

    /// <summary>
    /// إلغاء مقعد واحد داخل الحجز (طلب المالك ٢٤ ديسمبر): يُسترد مدفوعه وحده ويبقى باقي الحجز كما هو.
    /// (زر «إلغاء التذكرة» في شاشة العرض يُلغي الحجز كله — وهذا مختلف مقصود.)
    /// </summary>
    [RequireCapability(Capability.CancelTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelSeat(int id, int ticketId, string? idem, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // رقم العملية (قرار المالك ٣١ ديسمبر): لا استرداد مكرَّر لنفس الإلغاء.
        var idemSvc = new CodeBus.Core.Services.IdempotencyService(_db);
        if (!await idemSvc.TryReserveAsync(idem, "cancel", ct))
        {
            TempData["Error"] = "هذه العملية سُجّلت بالفعل — لم يُسترد مبلغ ثانٍ.";
            return RedirectToAction(nameof(View), new { id });
        }
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return NotFound();
        var paid = CodeBus.Core.Services.BookingService.EffectivePaid(ticket, "cash")
                 + CodeBus.Core.Services.BookingService.EffectivePaid(ticket, "wallet")
                 + CodeBus.Core.Services.BookingService.EffectivePaid(ticket, "insta")
                 + CodeBus.Core.Services.BookingService.EffectivePaid(ticket, "sub");
        var result = await _booking.CancelTicketAsync(ticketId, "إلغاء مقعد من شاشة تعديل الحجز", actor, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Edit), new { id });
        }
        TempData["Success"] = $"أُلغي المقعد {ticket.SeatNumber} (تذكرة {ticket.TicketNumber}) ورُدّ مدفوعه وحده {Fmt.Money(paid)} — باقي الحجز كما هو.";
        var key = ticket.Group ?? ticket.TicketNumber;
        var next = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == key && t.Status == CodeBus.Core.Domain.TicketStatus.Issued)
            .OrderBy(t => t.SeatNumber).Select(t => (int?)t.Id).FirstOrDefaultAsync(ct);
        return next is int nextId ? RedirectToAction(nameof(Edit), new { id = nextId }) : RedirectToAction(nameof(Search));
    }
}
