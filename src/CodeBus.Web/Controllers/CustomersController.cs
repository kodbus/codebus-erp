using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>العملاء والمواقف.</summary>
[Authorize]
public class CustomersController : Controller
{
    private readonly CustomerService _customers;
    private readonly OfficeService _offices;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SubscriptionService _subscriptions;

    public CustomersController(CustomerService customers, OfficeService offices,
        CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock, SubscriptionService subscriptions)
    {
        _db = db;
        _clock = clock;
        _subscriptions = subscriptions;
        _customers = customers;
        _offices = offices;
    }

    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Index(string? q, int? officeId, string? f, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var customers = await _customers.CustomersAsync(q, effectiveOffice, ct);
        // موظف الحجز يرى عملاءه وركابه هو فقط (حسب من أصدر التذكرة/الاشتراك)، والمالك والمدير والمحاسب يرون الكل.
        var ownOnly = !(actor.Role is Role.Owner or Role.Manager or Role.Trainer or Role.Accountant);
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status != TicketStatus.Cancelled && (!ownOnly || t.IssuedByUserId == actor.UserId))
            .ToListAsync(ct);
        var subs = await _db.Subscriptions.AsNoTracking()
            .Where(s => !ownOnly || s.UserId == actor.UserId)
            .ToListAsync(ct);
        var packages = await _db.SubscriptionPackages.AsNoTracking().Where(p => p.IsActive).ToListAsync(ct);
        var today = Fmt.ToCairo(_clock.UtcNow).Date;

        static string Key(string? phone) => new string((phone ?? "").Where(char.IsDigit).ToArray());
        var byPhone = tickets.GroupBy(t => Key(t.PassengerPhone)).ToDictionary(g => g.Key, g => g.ToList());
        var subByPhone = subs.GroupBy(s => Key(s.Phone)).ToDictionary(g => g.Key, g => g.ToList());

        var rows = customers.Select(c =>
        {
            var k = Key(c.Phone);
            var mine = byPhone.TryGetValue(k, out var list) ? list : new List<Ticket>();
            var mySubs = subByPhone.TryGetValue(k, out var sl) ? sl : new List<Subscription>();
            var active = mySubs.Where(s => s.EndDate.Date >= today && s.Used < s.Trips).ToList();
            var subText = active.Count > 0
                ? $"{active[0].PackageName} — متبقٍ {active[0].Trips - active[0].Used}"
                : (mySubs.Count > 0 ? "منتهي" : "—");
            var last = mine.Count > 0 ? Fmt.Date(mine.Max(t => t.IssuedAtUtc)) : "—";
            return new CustomerStat(c.Id, c.FullName, c.Phone, c.StationName ?? "—", subText,
                mine.Count, mine.Sum(t => t.PaidAmount), mine.Sum(t => t.DueAmount), last);
        }).ToList();

        var filter = string.IsNullOrWhiteSpace(f) ? "all" : f!;
        var filtered = filter switch
        {
            "due" => rows.Where(r => r.Due > 0).ToList(),
            "repeat" => rows.Where(r => r.Trips > 1).ToList(),
            "subs" => rows.Where(r => r.Subscription != "—").ToList(),
            _ => rows
        };

        var activeSubs = subs.Where(s => s.EndDate.Date >= today && s.Used < s.Trips).ToList();

        return View(new CustomersViewModel
        {
            Filter = filter,
            Rows = filtered,
            Total = rows.Count,
            WithDue = rows.Count(r => r.Due > 0),
            TotalDue = rows.Sum(r => r.Due),
            Repeaters = rows.Count(r => r.Trips > 1),
            ActiveSubs = activeSubs.Count,
            SubsTripsLeft = activeSubs.Sum(s => s.Trips - s.Used),
            SubsExpiring = activeSubs.Count(s => s.EndDate.Date <= today.AddDays(7)),
            Packages = packages,
            Customers = customers,
            Stations = await _customers.StationsAsync(ct),
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            Search = q
        });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string fullName, string? phone, int? stationId, string? note,
        int? packageId, int? subTrips, decimal? subPaid, CancellationToken ct)
    {
        var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length > 0)
        {
            var existing = await _customers.CustomersAsync(null, null, ct);
            if (existing.Any(c => new string((c.Phone ?? "").Where(char.IsDigit).ToArray()) == digits))
            {
                TempData["Error"] = "الرقم مستخدم لعميل آخر";
                return RedirectToAction(nameof(Index));
            }
        }
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _customers.AddAsync(actor, fullName, phone, stationId, note, null, null, ct);
        if (result.Succeeded && packageId is > 0)
        {
            var sell = await _subscriptions.SellAsync(actor, new SellSubscriptionRequest
            {
                CustomerName = fullName,
                Phone = phone,
                PackageId = packageId.Value,
                Trips = subTrips ?? 0,
                Price = subPaid ?? 0,
                PaymentMethod = "cash"
            }, ct);
            TempData[sell.Succeeded ? "Success" : "Error"] = sell.Succeeded
                ? "حُفظ العميل مع اشتراك"
                : sell.Error;
            return RedirectToAction(nameof(Index));
        }
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? $"أُضيف العميل {result.Value!.FullName}." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, string fullName, string? phone, int? stationId, string? note, CancellationToken ct)
    {
        var result = await _customers.UpdateAsync(User.ToActor(Machine.Describe(HttpContext)), id, fullName, phone, stationId, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظت بيانات العميل." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Merge(int sourceId, int targetId, CancellationToken ct)
    {
        var result = await _customers.MergeAsync(User.ToActor(Machine.Describe(HttpContext)), sourceId, targetId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "دُمج العميلان." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>«＋ اشتراك» من صف العميل (القديمة: subForm داخل شاشة العملاء).</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Subscribe(SellSubscriptionRequest model, CancellationToken ct)
    {
        var result = await _subscriptions.SellAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم بيع اشتراك {model.Trips} رحلة حتى {Fmt.Date(result.Value!.EndDate)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> AddStation(string name, string? governorate, CancellationToken ct)
    {
        var result = await _customers.AddStationAsync(User.ToActor(Machine.Describe(HttpContext)), name, governorate, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? $"أُضيف الموقف {result.Value!.Name}." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>كشف حساب العميل: تذاكره ومدفوعاته ومتبقيه.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Statement(int id, CancellationToken ct)
    {
        var customer = (await _customers.CustomersAsync(null, null, ct)).FirstOrDefault(c => c.Id == id);
        if (customer is null) return NotFound();
        var key = new string((customer.Phone ?? "").Where(char.IsDigit).ToArray());
        var all = await _db.Tickets.AsNoTracking().OrderByDescending(t => t.IssuedAtUtc).ToListAsync(ct);
        var mine = all.Where(t => new string((t.PassengerPhone ?? "").Where(char.IsDigit).ToArray()) == key).ToList();
        ViewData["Customer"] = customer;
        // نقاط الراكب (قرار المالك ٢٥ ديسمبر): الرصيد يظهر في شاشة العميل.
        ViewData["Points"] = await new LoyaltyService(_db, _clock, new AuditService(_db, _clock)).BalanceAsync(customer.Phone, ct);
        return View(mine);
    }

    /// <summary>
    /// بند ٤٩ — بروفايل الراكب وتاريخه: كل رحلاته وتفضيلاته في مكان واحد قبل الحجز.
    /// قراءة فقط: لا يكتب شيئًا ولا يمسّ الخزينة. التفضيلات مستخرجة من تذاكره فعلًا.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Profile(int id, CancellationToken ct)
    {
        var customer = (await _customers.CustomersAsync(null, null, ct)).FirstOrDefault(c => c.Id == id);
        if (customer is null) return NotFound();
        var key = new string((customer.Phone ?? "").Where(char.IsDigit).ToArray());
        if (key.Length == 0) return View(new PassengerProfileViewModel { Customer = customer });

        var all = await _db.Tickets.AsNoTracking().Include(t => t.Trip)
            .OrderByDescending(t => t.IssuedAtUtc).ToListAsync(ct);
        var mine = all.Where(t => new string((t.PassengerPhone ?? "").Where(char.IsDigit).ToArray()) == key).ToList();

        var offices = (await _offices.ListAsync(false, ct)).ToDictionary(o => o.Id, o => o.Name);
        var stations = (await _customers.StationsAsync(ct)).ToDictionary(s => s.Id, s => s.Name);
        var now = _clock.UtcNow;

        static string St(CodeBus.Core.Domain.TicketStatus s) => s switch
        {
            CodeBus.Core.Domain.TicketStatus.Cancelled => "ملغاة",
            CodeBus.Core.Domain.TicketStatus.NoShow => "لم يحضر",
            CodeBus.Core.Domain.TicketStatus.PendingReview => "للمراجعة",
            _ => "سارية"
        };
        PassengerTripRow Row(CodeBus.Core.Domain.Ticket t) => new(
            t.Id, t.TicketNumber,
            Fmt.DateTime12(t.Trip?.DepartureAtUtc ?? t.IssuedAtUtc),
            t.Trip?.LineName ?? "—",
            (t.Trip?.OriginCity ?? "—") + " ← " + (t.Trip?.DestinationCity ?? "—"),
            t.SeatNumber, t.Price, t.PaidAmount, t.DueAmount, St(t.Status),
            offices.TryGetValue(t.OfficeId, out var on) ? on : "—");

        var live = mine.Where(t => t.Status != CodeBus.Core.Domain.TicketStatus.Cancelled).ToList();
        var rows = mine.Select(Row).ToList();
        var upcoming = mine.Where(t => t.Status == CodeBus.Core.Domain.TicketStatus.Issued
                                       && (t.Trip?.DepartureAtUtc ?? t.IssuedAtUtc) >= now)
            .OrderBy(t => t.Trip!.DepartureAtUtc).Select(Row).ToList();

        // ==== التفضيلات: من التذاكر نفسها، بأغلبية التكرار ====
        var prefs = new List<(string, string)>();
        string TopLine = "—";
        var byLine = live.Where(t => t.Trip is not null).GroupBy(t => t.Trip!.LineName)
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        if (byLine is not null)
        {
            TopLine = $"{byLine.Key} ({Fmt.Int(byLine.Count())} رحلة)";
            prefs.Add(("الخط الغالب", TopLine));
        }
        var bySeat = live.GroupBy(t => t.SeatNumber).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (bySeat is not null && bySeat.Count() > 1)
            prefs.Add(("المقعد المفضّل", $"مقعد {bySeat.Key} (مرّات: {Fmt.Int(bySeat.Count())})"));
        var byBoard = live.Where(t => t.BoardStationId is not null).GroupBy(t => t.BoardStationId!.Value)
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        if (byBoard is not null && stations.TryGetValue(byBoard.Key, out var bst))
            prefs.Add(("محطة الصعود الغالبة", $"{bst} (مرّات: {Fmt.Int(byBoard.Count())})"));
        var byPay = live.Where(t => !string.IsNullOrWhiteSpace(t.PayMethod)).GroupBy(t => t.PayMethod!)
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        if (byPay is not null)
        {
            var pn = byPay.Key switch { "cash" => "نقدي", "wallet" => "محفظة", "insta" => "إنستاباي", "sub" => "اشتراك", _ => byPay.Key };
            prefs.Add(("طريقة الدفع الغالبة", pn));
        }
        if (live.Count > 0)
        {
            prefs.Add(("متوسط سعر التذكرة", Fmt.Money(decimal.Round(live.Average(t => t.Price), 2))));
            var last = live.OrderByDescending(t => t.Trip?.DepartureAtUtc ?? t.IssuedAtUtc).First();
            prefs.Add(("آخر رحلة", Fmt.Date(last.Trip?.DepartureAtUtc ?? last.IssuedAtUtc) + " — " + (last.Trip?.LineName ?? "—")));
        }
        var noShow = mine.Count(t => t.Status == CodeBus.Core.Domain.TicketStatus.NoShow);
        if (noShow > 0) prefs.Add(("مرات عدم الحضور", Fmt.Int(noShow)));

        return View(new PassengerProfileViewModel
        {
            Customer = customer,
            Trips = live.Count,
            Paid = live.Sum(t => t.PaidAmount),
            Due = live.Sum(t => t.DueAmount),
            Cancelled = mine.Count(t => t.Status == CodeBus.Core.Domain.TicketStatus.Cancelled),
            NoShow = noShow,
            Points = await new LoyaltyService(_db, _clock, new AuditService(_db, _clock)).BalanceAsync(customer.Phone, ct),
            CustomerSince = customer.CreatedAtUtc == default ? "—" : Fmt.Date(customer.CreatedAtUtc),
            Preferences = prefs,
            Upcoming = upcoming,
            History = rows
        });
    }
}
