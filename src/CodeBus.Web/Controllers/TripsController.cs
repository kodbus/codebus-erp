using Microsoft.EntityFrameworkCore;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

[Authorize]
public class TripsController : Controller
{
    private readonly TripService _trips;
    private readonly BookingService _booking;
    private readonly CancellationService _cancellations;
    private readonly OfficeService _offices;
    private readonly CashBoxService _cashBoxes;
    private readonly FleetService _fleet;

    private readonly SettingsService _settings;
    private readonly IAppClock _clock;
    private readonly HoldService _holds;
    private readonly EmployeeTreasuryService _employeeTreasury;
    private readonly AuditService _audit;
    private readonly SupervisorService _supervisors;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly LineTemplateService _lineTemplates;
    private readonly TripMergeSuggestionService _merge;

    private readonly BackupService? _backups;

    public TripsController(TripService trips, BookingService booking, CancellationService cancellations, OfficeService offices, FleetService fleet, SettingsService settings, HoldService holds, AuditService audit, SupervisorService supervisors, IAppClock clock, CodeBus.Core.Data.CodeBusDbContext db, EmployeeTreasuryService employeeTreasury, CashBoxService cashBoxes, LineTemplateService lineTemplates, TripMergeSuggestionService merge, BackupService? backups = null)
    {
        _backups = backups;
        _trips = trips;
        _booking = booking;
        _cancellations = cancellations;
        _offices = offices;
        _cashBoxes = cashBoxes;
        _fleet = fleet;
        _settings = settings;
        _clock = clock;
        _holds = holds;
        _employeeTreasury = employeeTreasury;
        _audit = audit;
        _supervisors = supervisors;
        _db = db;
        _lineTemplates = lineTemplates;
        _merge = merge;
    }

    /// <summary>قراءة توزيع المقاعد المحفوظ لعرضه في النموذج.</summary>
    private static IReadOnlyList<(int OfficeId, int From, int To)> ParseAlloc(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<(int, int, int)>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.EnumerateObject()
                .Select(p => (int.Parse(p.Name), p.Value.GetProperty("f").GetInt32(), p.Value.GetProperty("t").GetInt32()))
                .OrderBy(x => x.Item2)
                .ToList();
        }
        catch { return Array.Empty<(int, int, int)>(); }
    }



    /// <summary>تواريخ التكرار المطلوبة (غير تاريخ الرحلة الأولى).</summary>
    private static IEnumerable<string> RepeatDatesFor(CreateTripRequest model)
    {
        var count = Math.Clamp(model.RepeatCount, 1, 61);
        if (count <= 1) yield break;
        if (!DateOnly.TryParse(model.Date, out var first)) yield break;

        if (string.Equals(model.RepeatMode, "custom", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var raw in (model.RepeatDates ?? Array.Empty<string>()).Distinct())
            {
                if (DateOnly.TryParse(raw, out var d) && d != first) yield return d.ToString("yyyy-MM-dd");
            }
            yield break;
        }

        var step = int.TryParse(model.RepeatMode, out var s) && s > 0 ? s : 1;
        for (var i = 1; i < count; i++)
            yield return first.AddDays(step * i).ToString("yyyy-MM-dd");
    }

    /// <summary>نسخة من الطلب بتاريخ آخر مع نفس كل الحقول.</summary>
    private static CreateTripRequest CloneForDate(CreateTripRequest model, string date) => new()
    {
        LineName = model.LineName, OriginCity = model.OriginCity, DestinationCity = model.DestinationCity,
        Date = date, Time = model.Time, DurationMinutes = model.DurationMinutes,
        BusNumber = model.BusNumber, SeatCapacity = model.SeatCapacity, TicketPrice = model.TicketPrice,
        OfficeId = model.OfficeId, BusId = model.BusId, DriverId = model.DriverId,
        SupervisorId = model.SupervisorId, DriverPay = model.DriverPay, SupervisorPay = model.SupervisorPay,
        Notes = model.Notes, IsExternal = model.IsExternal, IsCharter = model.IsCharter, CharterEntity = model.CharterEntity,
        SharedOffice = model.SharedOffice, AllocOffice = model.AllocOffice, AllocFrom = model.AllocFrom, AllocTo = model.AllocTo,
        IntermediateName = model.IntermediateName, IntermediateTime = model.IntermediateTime,
        BoardStation = model.BoardStation, AlightStation = model.AlightStation,
        RepeatCount = 1
    };

    /// <summary>تعبئة قوائم المحطات (صعود/نزول/وسيطة) للنموذج — تُستخدم في الإنشاء والتعديل وعند فشل التحقق.</summary>
    private Task<IReadOnlyList<CodeBus.Core.Domain.Station>> StationsAsync(CancellationToken ct, bool cairoToSaid = false)
    {
        // ترتيب خط السير (أمر المالك ٢٤ ديسمبر: «رتب المحطات»)، ويُعكس في اتجاه القاهرة ← الصعيد.
        IReadOnlyList<CodeBus.Core.Domain.Station> ordered = StationOrdering.Load(_db, cairoToSaid);
        return Task.FromResult(ordered);
    }


    /// <summary>مجموعة كل محطة (صعيد/قاهرة) من مجموعة مكتبها — لازمة لقاعدة «لا تتقاطع قائمتا الصعود والنزول».</summary>
    private async Task<Dictionary<int, string>> StationGroupsAsync(CancellationToken ct)
    {
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Group }).ToListAsync(ct);
        var byOffice = offices.ToDictionary(o => o.Id, o => (o.Group ?? string.Empty).Trim().ToLowerInvariant());
        var stations = await _db.Stations.AsNoTracking().Select(x => new { x.Id, x.OfficeId }).ToListAsync(ct);
        // احتياط حين لا يكون لمكتب المحطة مجموعة: الأسماء من المصدر الواحد StationOrdering (أمر المالك ٣١ ديسمبر).
        var saidNames = StationOrdering.SaidRoute;
        var cairoNames = StationOrdering.CairoRoute;
        // توحيد الحروف: التاء المربوطة تُقارَن كالهاء (القاهرة/القاهره) والألف بأشكالها والياء.
        static string Norm(string v) => new string((v ?? string.Empty).Where(ch => !char.IsWhiteSpace(ch) && ch != '-' && ch != '_').ToArray())
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');
        var said = saidNames.Select(Norm).ToHashSet();
        var cairo = cairoNames.Select(Norm).ToHashSet();

        var names = await _db.Stations.AsNoTracking().Select(x => new { x.Id, x.Name, x.Governorate }).ToListAsync(ct);
        var governorates = names.ToDictionary(x => x.Id, x => x.Governorate ?? string.Empty);
        var byId = names.ToDictionary(x => x.Id, x => x.Name);

        var result = new Dictionary<int, string>();
        foreach (var st in stations)
        {
            var g = st.OfficeId is not null && byOffice.TryGetValue(st.OfficeId.Value, out var og) ? og : string.Empty;
            if (string.IsNullOrEmpty(g) && byId.TryGetValue(st.Id, out var nm))
            {
                var key = Norm(nm);
                if (said.Contains(key)) g = "said";
                else if (cairo.Contains(key)) g = "cairo";
            }
            // احتياط أخير: المحافظة نفسها تحدد الاتجاه (طلب المالك ٢٤ ديسمبر: محطات القاهرة تبع القاهرة).
            if (string.IsNullOrEmpty(g) && byId.TryGetValue(st.Id, out var nm2))
            {
                var gov = governorates.TryGetValue(st.Id, out var gv) ? Norm(gv) : string.Empty;
                if (gov.Contains("القاهره") || gov.Contains("الجيزه") || gov.Contains("القليوبيه")) g = "cairo";
                else if (gov.Contains("سوهاج") || gov.Contains("قنا") || gov.Contains("اسيوط") || gov.Contains("المنيا") || gov.Contains("بني سويف") || gov.Contains("الاقصر")) g = "said";
            }
            result[st.Id] = g;
        }
        return result;
    }

    /// <summary>محطات الرحلة المسموحة؛ وإن لم تُحدَّد تُعرض كل المحطات (كما في القديمة: الافتراضي كل محطات الخط).</summary>
    private async Task<IReadOnlyList<CodeBus.Core.Domain.Station>> StationOptionsAsync(string? allowedJson, CancellationToken ct, bool cairoToSaid = false)
    {
        var all = await StationsAsync(ct, cairoToSaid);
        var ids = TripService.StationIdsOf(allowedJson);
        return ids.Count == 0 ? all : all.Where(st => ids.Contains(st.Id)).ToList();
    }

    /// <summary>
    /// تصفية المحطات باتجاه الرحلة (طلب المالك ٢٤ ديسمبر): رحلة تبدأ من الصعيد لا تعرض محطات القاهرة
    /// في قائمة الصعود، ولا محطات الصعيد في قائمة النزول — والعكس للرحلة التي تبدأ من القاهرة.
    /// المحطات التي لا اتجاه لها تظهر في القائمتين.
    /// </summary>
    private async Task<(IReadOnlyList<CodeBus.Core.Domain.Station> Board, IReadOnlyList<CodeBus.Core.Domain.Station> Alight)>
        DirectionalStationsAsync(CodeBus.Core.Domain.Trip trip, CancellationToken ct)
    {
        var groups = await StationGroupsAsync(ct);
        // ترتيب خط السير بحسب اتجاه الرحلة (أمر المالك ٢٤ ديسمبر).
        var cairoToSaid = StationOrdering.IsCairoToSaid(trip.OriginCity, trip.DestinationCity);
        var board = await StationOptionsAsync(trip.BoardStationsJson, ct, cairoToSaid);
        var alight = await StationOptionsAsync(trip.AlightStationsJson, ct, cairoToSaid);

        // اتجاه الرحلة: مجموعة مكتب الرحلة، وإلا من اسم مدينة الانطلاق.
        var group = (await _db.Offices.AsNoTracking().Where(o => o.Id == trip.OfficeId)
            .Select(o => o.Group).FirstOrDefaultAsync(ct) ?? string.Empty).Trim().ToLowerInvariant();
        if (group.Length == 0)
        {
            static string N(string v) => new string((v ?? string.Empty).Where(ch => !char.IsWhiteSpace(ch)).ToArray()).Replace('أ', 'ا').Replace('ى', 'ي');
            var origin = N(trip.OriginCity);
            var saidNames = StationOrdering.SaidRoute;
            var cairoNames = StationOrdering.CairoRoute.Append("القاهرة").ToArray();
            if (saidNames.Select(N).Any(origin.Contains)) group = "said";
            else if (cairoNames.Select(N).Any(origin.Contains)) group = "cairo";
        }
        if (group is not ("said" or "cairo")) return (board, alight);

        var opposite = group == "said" ? "cairo" : "said";
        IReadOnlyList<CodeBus.Core.Domain.Station> Filter(IReadOnlyList<CodeBus.Core.Domain.Station> list, string excluded)
            => list.Where(st => !(groups.TryGetValue(st.Id, out var g) && g == excluded)).ToList();
        return (Filter(board, opposite), Filter(alight, group));
    }

    /// <summary>مكتب تصفية قوائم التعديل: لا تصفية لمن يرى كل المكاتب، وإلا مكتب الرحلة.</summary>
    private static int? EditLookupOffice(Actor actor, int? tripOfficeId)
        => actor.SeesAllOffices ? (int?)null : (actor.OfficeId ?? tripOfficeId);

    /// <summary>تعديل الرحلة: نموذج بكل الحقول، من داخل شاشة الرحلة.</summary>
    [RequireCapability(Capability.CreateTrip)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var details = await _trips.GetDetailsAsync(id, actor, ct);
        if (details is null)
        {
            // رسالة عربية واضحة بدل صفحة فارغة ٤٠٤ (عطب تجارب الموظف ٢٦ ديسمبر).
            var exists = await _db.Trips.AsNoTracking().AnyAsync(t => t.Id == id, ct);
            if (!exists) return NotFound();
            TempData["Error"] = "هذه الرحلة لمكتب آخر — لا تملك صلاحية فتحها.";
            return RedirectToAction(nameof(Index));
        }
        var trip = details.Trip;
        var cairo = Fmt.ToCairo(trip.DepartureAtUtc);
        // البند ٦: قبل الحفظ — كم راكبًا سيُعتبر متأثرًا إن تغيّر الموعد.
        ViewData["IssuedTicketCount"] = await _db.Tickets.AsNoTracking()
            .CountAsync(t => t.TripId == trip.Id && t.Status == TicketStatus.Issued, ct);
        ViewData["CurrentDepartureText"] = Fmt.DateTime12(trip.DepartureAtUtc);
        return View(new TripCreateViewModel
        {
            Request = new CreateTripRequest
            {
                LineName = trip.LineName,
                OriginCity = trip.OriginCity,
                DestinationCity = trip.DestinationCity,
                Date = cairo.ToString("yyyy-MM-dd"),
                Time = cairo.ToString("HH:mm"),
                BusNumber = trip.BusNumber,
                SeatCapacity = trip.SeatCapacity,
                TicketPrice = trip.TicketPrice,
                OfficeId = trip.OfficeId,
                BusId = trip.BusId,
                DriverId = trip.DriverId,
                DurationMinutes = (int)Math.Max(30, (trip.ArrivalAtUtc - trip.DepartureAtUtc).TotalMinutes),
                IsExternal = trip.IsExternal,
                IsCharter = trip.IsCharter,
                CharterEntity = trip.CharterEntity
            },
            Offices = await _offices.ListAsync(true, ct),
            // عطب ٢٧ ديسمبر: كانت القوائم تُرشَّح على مكتب الرحلة وحده، فإذا كانت حافلات المكتب
            // مسجّلة على مكتب آخر ظهرت القوائم فارغة («— اختر الحافلة —» بلا خيارات).
            // المالك والمدير يريان كل المكاتب — كما في شاشة إنشاء الرحلة نفسها.
            Buses = await _fleet.ListBusesAsync(actor, EditLookupOffice(actor, trip.OfficeId), ct),
            Drivers = await _fleet.ListDriversAsync(actor, EditLookupOffice(actor, trip.OfficeId), ct),
            Supervisors = (await _supervisors.ListAsync(true, ct))
                .Where(x => EditLookupOffice(actor, trip.OfficeId) is null || x.OfficeId == null || x.OfficeId == trip.OfficeId).ToList(),
            Alloc = ParseAlloc(trip.SeatAllocJson),
            SharedOffices = TripService.SharedOf(trip.SharedOfficesJson),
            CanChooseOffice = actor.SeesAllOffices,
            EditTripId = trip.Id,
            Stations = await StationsAsync(ct),
            StationGroups = await StationGroupsAsync(ct),
            Intermediate = TripService.IntermediateOf(trip.IntermediateStationsJson),
            BoardStationIds = TripService.StationIdsOf(trip.BoardStationsJson),
            AlightStationIds = TripService.StationIdsOf(trip.AlightStationsJson),
            LineTemplates = await _lineTemplates.ListAsync(actor, false, trip.OfficeId, ct),
            PriceHints = await _lineTemplates.LinePriceHintsAsync(ct)
        });
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, CreateTripRequest request, CancellationToken ct)
    {
        var result = await _trips.UpdateAsync(User.ToActor(Machine.Describe(HttpContext)), id, request, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظت تعديلات الرحلة." : result.Error;
        return result.Succeeded
            ? RedirectToAction(nameof(Details), new { id })
            : RedirectToAction(nameof(Edit), new { id });
    }

    /// <summary>
    /// تأخير الرحلة من نافذة «إخبار العميل بتأخر الرحلة»: يعدّل الموعد المخزَّن نفسه (مصدر واحد للبيانات)
    /// ويحفظ الموعد السابق على التذاكر، ثم تُفتح رسائل الركاب بالوقتين السابق والجديد.
    /// </summary>
    /// <summary>حفظ الأوقات الفعلية (إقلاع/وصول) من صفحة الرحلة — للمشرف أو المدير.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetActualTimes(int id, string? departedAt, string? arrivedAt, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        static DateTime? Parse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var local)
                ? Fmt.FromCairo(local)
                : (DateTime?)null;
        }
        var result = await _trips.SetActualTimesAsync(actor, id, Parse(departedAt), Parse(arrivedAt), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "حُفظت الأوقات الفعلية للرحلة."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delay(int id, int minutes, CancellationToken ct)
    {
        var result = await _trips.DelayAsync(User.ToActor(Machine.Describe(HttpContext)), id, minutes, ct);
        if (!result.Succeeded)
            return Json(new { ok = false, error = result.Error, code = result.Code });

        var v = result.Value!;
        string Long(DateTime utc) => Fmt.DayName(utc) + " " + Fmt.Date(utc) + " — " + Fmt.Time12(utc);
        return Json(new
        {
            ok = true,
            previous = Long(v.PreviousUtc),
            next = Long(v.NextUtc),
            previousDay = Fmt.DayName(v.PreviousUtc),
            previousDate = Fmt.Date(v.PreviousUtc),
            previousTime = Fmt.Time12(v.PreviousUtc),
            nextDay = Fmt.DayName(v.NextUtc),
            nextDate = Fmt.Date(v.NextUtc),
            nextTime = Fmt.Time12(v.NextUtc),
            nextIso = v.NextUtc.ToString("yyyy-MM-ddTHH:mm:ss") + "Z"
        });
    }

    /// <summary>المقاعد المتاحة: كل رحلة قادمة بمخطط مقاعدها، كما في شاشة القديمة.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Seats(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var upcoming = await _trips.UpcomingAsync(20, actor, ct);
        var list = new List<(Trip, TripDetails)>();
        foreach (var trip in upcoming)
        {
            var details = await _trips.GetDetailsAsync(trip.Id, actor, ct);
            if (details is not null) list.Add((trip, details));
        }
        ViewData["Title"] = "المقاعد المتاحة";
        return View(new SeatsViewModel { Trips = list, TotalAvailable = list.Sum(x => x.Item2.AvailableSeats) });
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(string? q, string? date, int? status, int? officeId, string? group, bool? external, bool? charter, CancellationToken ct)
    {
        // أمر المالك ٢٧ ديسمبر: الرحلات الخارجية شاشة مستقلة — أي وصول قديم عبر ?external=true يُحوَّل إليها،
        // فلا يرى المستخدم «الرحلات العادية» عند طلب الخارجية.
        if (external == true) return RedirectToAction("Index", "ExternalTrips");
        var actor = User.ToActor(Machine.Describe(HttpContext));

        // شاشة «الملغاة»: سبب منع حذف كل رحلة، ظاهرًا بجانبها (طلب main ٢٦ ديسمبر).
        if (status == (int)TripStatus.Cancelled)
        {
            try { ViewBag.PurgeBlockers = await _trips.PurgeBlockersAsync(actor, ct); }
            catch { ViewBag.PurgeBlockers = new Dictionary<int, string>(); }
        }

        DateTime? fromUtc = null, toUtc = null;
        if (!string.IsNullOrWhiteSpace(date) && Fmt.TryParseCairo(date, "00:00", out var dayStart))
        {
            fromUtc = dayStart;
            toUtc = dayStart.AddDays(1);
            // قاعدة ٢:٠٠ ص: من يفتح «اليوم» قبل الثانية صباحًا يرى يوم العمل نفسه (أمس + اليوم)،
            // لا يومًا فارغًا لم تبدأ رحلاته بعد.
            var cairoNow = Fmt.ToCairo(_clock.UtcNow);
            if (dayStart.Date == cairoNow.Date && cairoNow.Hour < OperationalDay.TripCloseHour)
                fromUtc = Fmt.FromCairo(dayStart.Date.AddDays(-1));
        }

        TripStatus? statusFilter = status is not null && Enum.IsDefined(typeof(TripStatus), status.Value)
            ? (TripStatus)status.Value
            : null;

        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var trips = await _trips.SearchAsync(new TripQuery
        {
            Search = q,
            Status = statusFilter,
            FromUtc = fromUtc,
            ToUtc = toUtc,
            OfficeId = effectiveOffice,
            Group = group is "said" or "cairo" ? group : null,
            // أمر المالك ٢٧ ديسمبر: الرحلات الخارجية شاشة مستقلة — لا تظهر في شاشة الرحلات العادية.
            External = external == true,
            Charter = charter == true ? true : null
        }, actor, ct);

        var sold = await _trips.SoldCountsAsync(trips.Select(t => t.Id), ct);

        // أرقام بطاقات شاشة الرحلات: اليوم والقادمة والمقاعد والإشغال.
        var nowUtc = _clock.UtcNow;
        // قاعدة المالك ٢٨ ديسمبر: يوم عمل الرحلة ينتهي ٢:٠٠ ص لا منتصف الليل.
        var cairoToday = OperationalDay.TripDayStart(Fmt.ToCairo(nowUtc));
        var todayStartUtc = Fmt.FromCairo(cairoToday);
        var todayEndUtc = Fmt.FromCairo(OperationalDay.TripDayEnd(Fmt.ToCairo(nowUtc)));
        var scope = await _trips.SearchAsync(new TripQuery { OfficeId = effectiveOffice }, actor, ct);
        var todayTrips = scope.Where(t => t.DepartureAtUtc >= todayStartUtc && t.DepartureAtUtc < todayEndUtc && t.Status != TripStatus.Cancelled).ToList();
        var todaySold = await _trips.SoldCountsAsync(todayTrips.Select(t => t.Id), ct);

        return View(new TripsIndexViewModel
        {
            Trips = trips,
            Sold = sold,
            CommentCounts = await new TripCommentService(_db, _clock, _audit).CountsAsync(trips.Select(t => t.Id), ct),
            Search = q,
            Date = date,
            Status = statusFilter,
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            Offices = actor.SeesAllOffices ? await _offices.ListAsync(true, ct) : Array.Empty<Office>(),
            CanCreate = Permissions.Has(actor.Role, Capability.CreateTrip),
            TodayTrips = todayTrips.Count,
            UpcomingCount = scope.Count(t => t.Status == TripStatus.Scheduled && t.DepartureAtUtc >= nowUtc),
            TodaySeatsTotal = todayTrips.Sum(t => t.SeatCapacity),
            TodaySeatsSold = todayTrips.Sum(t => todaySold.TryGetValue(t.Id, out var c2) ? c2 : 0),
            ExternalOnly = external == true,
            CharterOnly = charter == true,
            Group = group is "said" or "cairo" ? group : null,
            External = external == true});
    }

    /// <summary>
    /// تذكير ركاب الرحلة (أمر المالك ٢٩ ديسمبر): صفحة واحدة فيها لكل راكب رسالة جاهزة (الموعد والمحطة والمقعد)
    /// ورابط واتساب يُفتح بضغطة واحدة. لا إرسال جماعي آلي: لا خدمة مدفوعة، ولا نَعِد بما لا يمكن.
    /// </summary>
    [RequireCapability(Capability.ChangeTripStatus)]
    public async Task<IActionResult> Reminders(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var details = await _trips.GetDetailsAsync(id, actor, ct);
        if (details is null) return NotFound();
        ViewData["Details"] = details;
        return View();
    }

    [RequireCapability(Capability.ChangeTripStatus)]
    [HttpPost]
    /// <summary>حذف رحلة فحص واحدة بملغاة بحركتها المالية وقيدها — يستخدمه فحص ما بعد النشر ولا يترك أثرًا.</summary>
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ChangeTripStatus)]
    public async Task<IActionResult> DeleteTestTrip(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // قفل قاعدة البيانات (أمر المالك ٢٩ ديسمبر): نسخة تلقائية قبل أي حذف كبير.
        try { await _backups?.CreateAutomaticAsync("قبل حذف رحلة فحص")!; } catch { }
        var result = await _trips.PurgeCancelledAsync(actor, ct, new[] { id });
        if (result.Succeeded && result.Value.Deleted > 0)
            TempData["Ok"] = $"حُذفت رحلة الفحص {id} مع حركتها المالية وقيدها.";
        else
            TempData["Error"] = "لم تُحذف رحلة الفحص — الحذف مسموح فقط لرحلة بلا حركة مالية وبلا قيد وبلا تذاكر سارية. رحلة عليها مال تُلغى بقيد عكسي ولا تُمحى.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    /// <summary>حذف الرحلات الملغاة من قائمة «الملغاة» — للمالك والمدير، مع تأكيد في الواجهة وسطر تدقيق.</summary>
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ChangeTripStatus)]
    public async Task<IActionResult> PurgeCancelled(string? group, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        try { await _backups?.CreateAutomaticAsync("قبل حذف الرحلات الملغاة")!; } catch { }
        var result = await _trips.PurgeCancelledAsync(actor, ct);
        if (result.Succeeded)
        {
            var r = result.Value;
            if (r.Deleted == 0)
            {
                // قل السبب الحقيقي لكل رحلة، لا سببًا واحدًا مضلِّلًا.
                var blockers = await _trips.PurgeBlockersAsync(actor, ct);
                var tripCodes = await _db.Trips.AsNoTracking()
                    .Where(t => blockers.Keys.Contains(t.Id))
                    .Select(t => new { t.Id, t.Code }).ToListAsync(ct);
                var lines = tripCodes.Select(x => $"{x.Code}: {blockers[x.Id]}").ToList();
                TempData["Error"] = lines.Count == 0
                    ? "لا توجد رحلة ملغاة قابلة للحذف."
                    : "لم تُحذف أي رحلة — الأسباب: " + string.Join("؛ ", lines);
            }
            else
            {
                TempData["Success"] =
                    $"حُذفت {r.Deleted} رحلة ملغاة مع حركاتها المالية: تذاكر محذوفة {r.TicketsDeleted}، " +
                    $"أُزيل من الخزينة {r.AmountRemoved:0.##} ج.م، قيود محذوفة: {(string.IsNullOrWhiteSpace(r.EntryNumbers) ? "لا يوجد" : r.EntryNumbers)}. " +
                    $"مجاميع اليومية قبل: مدين {r.DebitBefore:0.##} / دائن {r.CreditBefore:0.##} — بعد: مدين {r.DebitAfter:0.##} / دائن {r.CreditAfter:0.##} " +
                    $"({(r.Balanced ? "متوازنة" : "غير متوازنة — راجع فورًا")})." +
                    (r.Skipped > 0 ? $" تُركت {r.Skipped} رحلة عليها تذاكر سارية." : "");
            }
        }
        else
        {
            TempData["Error"] = result.Error;
        }
        return RedirectToAction(nameof(Index), new { group, status = (int)TripStatus.Cancelled });
    }

    /// <summary>
    /// بند ٧ + ٤٠ — إلغاء رحلة وترحيل ركابها (قرار المالك ٣٠ ديسمبر «الصح»):
    /// شاشة خطة أولًا (عدد الركاب، المقاعد الفارغة في كل رحلة بديلة، فرق السعر)، ولا يُنفَّذ شيء إلا بتأكيد.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> TransferPassengers(int id, CancellationToken ct)
    {
        var svc = new TripTransferService(_db, _audit, _clock, _trips);
        try
        {
            var plan = await svc.PlanAsync(id, ct);
            ViewData["Trip"] = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
            return View(plan);
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    [RequireCapability(Capability.ChangeTripStatus)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TransferPassengers(int id, int toTripId, CancellationToken ct)
    {
        var svc = new TripTransferService(_db, _audit, _clock, _trips);
        var res = await svc.TransferAsync(User.ToActor(Machine.Describe(HttpContext)), id, toTripId, ct);
        if (res.Succeeded)
        {
            var o = res.Value!;
            TempData["Success"] = $"تم ترحيل {o.Moved} راكبًا إلى الرحلة {o.TargetCode} ({Fmt.DateTime12(o.TargetDepartureUtc)})، " +
                $"وفرق السعر المحصَّل على المكاتب {Fmt.Money(o.Collected)}، وأُلغيت الرحلة مع عكس مصروفاتها وحدها " +
                $"({o.ReversedMovements} حركة بمبلغ {Fmt.Money(o.ReversedAmount)}) — وإيراد التذاكر المنقولة لم يُعكس." +
                (o.Failures.Count == 0 ? "" : " · لم يُنقل: " + string.Join(" | ", o.Failures));
        }
        else
        {
            TempData["Error"] = res.Error;
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>إغلاق الرحلة يقطع التعامل قبل الساعة ٢ — للمالك والمدير فقط (قرار المالك ٢٨ ديسمبر).</summary>
    [RequireCapability(Capability.ChangeTripStatus)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Close(int id, CancellationToken ct)
    {
        var result = await _trips.CloseTripAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُغلقت الرحلة." : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }


    /// <summary>
    /// موجات الصعود (قرار ٣١ ديسمبر): وقت صعود لكل محطة على الرحلة — يُحفظ على الرحلة نفسها،
    /// ويظهر للعميل في صفحة الحجز العامة عند اختيار محطته. لا يمسّ أي تذكرة ولا تصميم طباعة.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveWaves(int id, List<int>? waveStationId, List<string>? waveTime, CancellationToken ct)
    {
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (trip is null) return NotFound();
        var map = new Dictionary<string, string>();
        if (waveStationId is not null && waveTime is not null)
        {
            for (var i = 0; i < waveStationId.Count && i < waveTime.Count; i++)
            {
                var t = (waveTime[i] ?? "").Trim();
                if (t.Length == 0) continue;
                if (!System.Text.RegularExpressions.Regex.IsMatch(t, @"^([01]?\d|2[0-3]):[0-5]\d$")) continue;
                map[waveStationId[i].ToString()] = t;
            }
        }
        trip.BoardWavesJson = map.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(map);
        _audit.Log(User.ToActor(Machine.Describe(HttpContext)), "موجات الصعود", "Trip", trip.Id.ToString(),
            map.Count == 0 ? "مسح موجات الصعود" : "موجات الصعود: " + string.Join(" · ", map.Select(kv => $"{kv.Key}={kv.Value}")));
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = map.Count == 0 ? "مُسحت موجات الصعود من الرحلة." : $"حُفظت موجات الصعود ({map.Count} محطة).";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>نقل تذكرة إلى مقعد آخر: يُنفَّذ فعلًا أو يردّ برسالة عربية صريحة — لا صمت.</summary>
    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveSeat(int id, int ticketId, int newSeat, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _trips.MoveSeatAsync(actor, ticketId, newSeat, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"نُقل المقعد إلى {newSeat}."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// «امضِ بالرحلة» لرحلة خاسرة (اختيار المالك ٢٦ ديسمبر): لا يُلغى ولا يُؤجَّل شيء تلقائيًّا،
    /// والضغط يُسجَّل في التدقيق بمن ضغط ومتى والسبب ومقدار الخسارة المتوقعة في تلك اللحظة.
    /// </summary>
    [RequireCapability(Capability.ChangeTripStatus)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ProceedLosing(int id, string? reason, CancellationToken ct)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (trip is null) return NotFound();
        var revenue = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == id && t.Status == CodeBus.Core.Domain.TicketStatus.Issued)
            .SumAsync(t => (decimal?)t.PaidAmount, ct) ?? 0m;
        var expense = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.TripId == id && t.Direction == CodeBus.Core.Domain.LedgerDirection.Out)
            .SumAsync(t => (decimal?)t.Amount, ct) ?? 0m;
        var loss = decimal.Round(expense - revenue, 2);
        var why = (reason ?? string.Empty).Trim();
        var actor = User.ToActor(Machine.Describe(HttpContext));
        _audit.Log(actor, "إمضاء رحلة خاسرة", "Trip", id.ToString(),
            $"رحلة {trip.Code} ({trip.LineName}) — الخسارة المتوقعة عند الإمضاء {Fmt.Money(loss)}؛ " +
            $"الإيراد المباع {Fmt.Money(revenue)} مقابل المصروف المسجَّل {Fmt.Money(expense)}؛ " +
            $"السبب: {(why.Length == 0 ? "غير مذكور" : why)}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = $"أُمضيت الرحلة {trip.Code} بقرار مسجَّل — الخسارة المتوقعة {Fmt.Money(loss)}.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [RequireCapability(Capability.ChangeTripStatus)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reopen(int id, string? reason, CancellationToken ct)
    {
        var result = await _trips.ReopenTripAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُعيد فتح الرحلة." : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// اقتراح دمج الرحلات الضعيفة (طلب main ٢٧ ديسمبر): عرض فقط — لا دمج ولا إلغاء ولا حجز،
    /// والقرار للمالك. يعتمد على إشغال حقيقي من التذاكر غير الملغاة.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    [HttpGet]
    public async Task<IActionResult> Merge(int? days, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var span = days ?? TripMergeSuggestionService.DefaultDaysAhead;
        var list = await _merge.FindAsync(scope, span, ct: ct);
        ViewData["Days"] = span;
        ViewData["ThresholdPct"] = await _merge.ThresholdPctAsync(ct);
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        return View(list);
    }

    /// <summary>
    /// البند ١٧: حافلات عليها تذكرة صيانة مفتوحة أو قيد العمل — تُعلَّم في قائمة الاختيار ولا تُسند.
    /// </summary>
    private async Task<HashSet<int>> MaintBusIdsAsync(IEnumerable<int> busIds, CancellationToken ct)
    {
        var ids = busIds.Distinct().ToList();
        if (ids.Count == 0) return new HashSet<int>();
        var busy = await _db.MaintenanceTickets.AsNoTracking()
            .Where(m => ids.Contains(m.BusId) && (m.Status == MaintenanceTicketStatus.Open || m.Status == MaintenanceTicketStatus.InProgress))
            .Select(m => m.BusId).Distinct().ToListAsync(ct);
        return busy.ToHashSet();
    }

    /// <summary>البند ٢٣: القوالب المحفوظة أولًا؛ وإن لم توجد، تُقترح من الرحلات السابقة فلا تبقى الخانة فارغة.</summary>
    private async Task<IReadOnlyList<LineTemplateView>> TemplatesOrSuggestionsAsync(Actor actor, int? officeId, CancellationToken ct)
    {
        var saved = await _lineTemplates.ListAsync(actor, false, officeId, ct);
        // أمر المالك ٢:٠٦ ص: القائمة = القوالب المحفوظة + الخطوط المسعّرة، بلا تكرار ومرتبة أبجديًا.
        var fromRoutes = await _lineTemplates.SuggestionsFromRoutesAsync(officeId, ct);
        var merged = saved.Concat(fromRoutes)
            .GroupBy(t => t.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
        if (merged.Count > 0) return merged;
        return await _lineTemplates.SuggestionsFromTripsAsync(officeId, 12, ct);
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var offices = await _offices.ListAsync(true, ct);
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        // المالك يرى حافلات وسائقي ومشرفي كل المكاتب حتى يختار، والقوائم مرتبة أبجديًا.
        var buses = (await _fleet.ListBusesAsync(actor, officeId, ct)).ToArray();
        ViewData["MaintBusIds"] = await MaintBusIdsAsync(buses.Select(b => b.Id), ct);
        var supervisors = (await _supervisors.ListAsync(true, ct))
            .Where(x => officeId is null || x.OfficeId == null || x.OfficeId == officeId).ToList();
        var drivers = (await _fleet.ListDriversAsync(actor, officeId, ct)).ToArray();

        return View(new TripCreateViewModel
        {
            Request = new CreateTripRequest
            {
                Date = Fmt.DateInputValue(DateTime.UtcNow.AddDays(1)),
                Time = "08:00",
                DurationMinutes = 180,
                OfficeId = officeId
            },
            Offices = offices,
            Buses = buses,
            Drivers = drivers,
            Supervisors = supervisors,
            CanChooseOffice = actor.SeesAllOffices,
            Stations = await StationsAsync(ct),
            LineTemplates = await TemplatesOrSuggestionsAsync(actor, officeId, ct),
            PriceHints = await _lineTemplates.LinePriceHintsAsync(ct)
        });
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateTripRequest model, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _trips.CreateAsync(actor, model, ct);
        if (!result.Succeeded || result.Value is null)
        {
            ModelState.AddModelError(string.Empty, result.Error);
            var officeId = actor.SeesAllOffices ? model.OfficeId : actor.OfficeId;
            return View(new TripCreateViewModel
            {
                Request = model,
                Offices = await _offices.ListAsync(true, ct),
                Buses = (await _fleet.ListBusesAsync(actor, officeId, ct)).ToArray(),
                Drivers = (await _fleet.ListDriversAsync(actor, officeId, ct)).ToArray(),
                Supervisors = (await _supervisors.ListAsync(true, ct)).Where(x => x.OfficeId == null || x.OfficeId == officeId).ToList(),
                CanChooseOffice = actor.SeesAllOffices,
                Stations = await StationsAsync(ct),
            StationGroups = await StationGroupsAsync(ct),
                Intermediate = TripService.IntermediateOf(TripService.BuildIntermediate(model.IntermediateName, model.IntermediateTime)),
                BoardStationIds = model.BoardStation ?? Array.Empty<int>(),
                AlightStationIds = model.AlightStation ?? Array.Empty<int>(),
                LineTemplates = await TemplatesOrSuggestionsAsync(actor, officeId, ct),
            PriceHints = await _lineTemplates.LinePriceHintsAsync(ct)
            });
        }

        // التكرار: إن طلب المستخدم أكثر من رحلة، تُنشأ البقية بنفس البيانات على التواريخ التالية — كما في القديمة.
        var extra = 0;
        var skipped = new List<string>();
        foreach (var date in RepeatDatesFor(model))
        {
            var copy = CloneForDate(model, date);
            var more = await _trips.CreateAsync(actor, copy, ct);
            if (more.Succeeded) extra++;
            else skipped.Add(date);
        }

        TempData["Success"] = extra == 0
            ? $"تم إنشاء الرحلة {result.Value.Code} بنجاح."
            : $"تم إنشاء الرحلة {result.Value.Code} و{extra} رحلة مكررة." +
              (skipped.Count > 0 ? $" تعذّر إنشاء {skipped.Count} تاريخًا (تعارض حافلة أو سائق): {string.Join("، ", skipped)}." : "");
        return RedirectToAction(nameof(Details), new { id = result.Value.Id });
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Details(int id, int? seat, CancellationToken ct)
    {
        // تنبيه الرحلة الخاسرة على شاشة الرحلة (اختيار المالك ٢٦ ديسمبر) — تنبيه فقط، والقرار للمالك.
        try
        {
            var rev = await _db.Tickets.AsNoTracking()
                .Where(t => t.TripId == id && t.Status == CodeBus.Core.Domain.TicketStatus.Issued)
                .SumAsync(t => (decimal?)t.PaidAmount, ct) ?? 0m;
            var exp = await _db.TreasuryTransactions.AsNoTracking()
                .Where(t => t.TripId == id && t.Direction == CodeBus.Core.Domain.LedgerDirection.Out)
                .SumAsync(t => (decimal?)t.Amount, ct) ?? 0m;
            if (exp > 0 && rev < exp) ViewData["Losing"] = new { Revenue = rev, Expense = exp, Loss = exp - rev };
        }
        catch { }

        // وكلاء الحجز النشطون — تظهر قائمتهم في نافذة البيع لنسبة التذكرة إليهم (عمولة ثابتة).
        try
        {
            ViewData["Agents"] = await _db.BookingAgents.AsNoTracking()
                .Where(a => a.IsActive).OrderBy(a => a.Name).ToListAsync(ct);
        }
        catch
        {
            ViewData["Agents"] = new List<CodeBus.Core.Domain.BookingAgent>();
        }
        // أمر المالك ٣٠ ديسمبر: خانة «تجاوز حدّ ائتمان الوكيل» تظهر للمالك وحده.
        ViewData["IsOwnerActor"] = User.ToActor(Machine.Describe(HttpContext)).Role == CodeBus.Core.Domain.Role.Owner;

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var details = await _trips.GetDetailsAsync(id, actor, ct);
        if (details is null)
        {
            // رحلة موجودة لكنها لمكتب آخر: رسالة عربية واضحة وزر رجوع بدل 404 بجسم فارغ (أمر main ٢٦ ديسمبر).
            var exists = await _db.Trips.AsNoTracking().AnyAsync(t => t.Id == id, ct);
            return exists
                ? RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح لك بعرض هذه الرحلة", message = "هذه الرحلة تتبع مكتبًا آخر، ولا يملك حسابك صلاحية عرضها." })
                : RedirectToAction("Denied", "Home", new { code = 404, title = "الرحلة غير موجودة", message = "رقم الرحلة غير موجود أو حُذفت. ارجع إلى قائمة الرحلات واختر رحلة أخرى." });
        }
        var canSeeCosts = Permissions.Has(actor.Role, Capability.ViewTreasury);
        // الأوقات الفعلية: يسجّلها المشرف أو المدير (أمر main ٢٨ ديسمبر).
        ViewData["CanActualTimes"] = actor.Role is Role.Owner or Role.Manager or Role.Trainer or Role.Supervisor;
        // سقف الخصم يظهر بجوار خانة «خصم (ج.م)» في شاشة البيع (قرار المالك ٢٦ ديسمبر) — القيمة نفسها التي يحكم بها الخادم.
        ViewData["MaxDiscountPercent"] = await _settings.GetAsync(
            CodeBus.Core.Services.SettingsService.SalesMaxDiscountPercent, "", ct);
        // نص «رسالة اطمئنان للركاب» المحفوظ في الإعدادات (قابل للتعديل من شاشة الإعدادات).
        ViewData["WellbeingMessage"] = await _settings.GetAsync(
            CodeBus.Core.Services.SettingsService.WellbeingMessage,
            CodeBus.Core.Services.SettingsService.DefaultWellbeingMessage, ct);
        // خزائن التحصيل: الخزائن المتعددة داخل المكتب (طلب المالك ٢٤ ديسمبر) — تُعرض خزائن المكاتب التي يحق له التعامل بها.
        var allOffices = await _offices.ListAsync(true, ct);
        var officeNames = allOffices.ToDictionary(o => o.Id, o => o.Name);
        var allBoxes = (await _cashBoxes.ListAsync(null, false, ct))
            .Where(b => actor.SeesAllOffices || actor.CanAccessOffice(b.Box.OfficeId))
            .Select(b => new CashBoxService.CashBoxLine(b.Box, b.Opening, b.In, b.Out))
            .ToList();
        ViewData["CashBoxList"] = allBoxes;
        ViewData["OfficeNames"] = officeNames;
        // خزنة كل محطة = خزنة مكتبها (أمر المالك ٢٤ ديسمبر: تتغيّر الخزنة تلقائيًا مع محطة الصعود).
        var stationOffices = await _db.Stations.AsNoTracking().Select(st => new { st.Id, st.OfficeId }).ToListAsync(ct);
        var stationBox = new Dictionary<int, int>();
        foreach (var st in stationOffices)
        {
            if (CashBoxService.BoxForOffice(allBoxes, st.OfficeId) is int bx) stationBox[st.Id] = bx;
        }
        ViewData["StationBoxMap"] = stationBox;
        ViewData["DefaultCashBoxId"] = allBoxes
            .FirstOrDefault(b => b.Box.OfficeId == (actor.OfficeId ?? details.Trip.OfficeId))?.Box.Id;
        ViewData["CashBoxes"] = actor.SeesAllOffices
            ? allOffices
            : allOffices.Where(o => actor.CanAccessOffice(o.Id)).ToList();
        ViewData["DefaultCashOfficeId"] = actor.OfficeId ?? details.Trip.OfficeId;
        var directionalStations = await DirectionalStationsAsync(details.Trip, ct);
        // «تحويل بين الموظفين»: أفراد المكتب نفسه فقط.
        var staffOffice = actor.OfficeId ?? details.Trip.OfficeId;
        ViewData["TransferStaff"] = await _db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.OfficeId == staffOffice)
            .OrderBy(u => u.FullName).ToListAsync(ct);

        // البند ١٨: رحلات العودة المرشّحة — رحلة معاكسة (من مدينة الوصول إلى مدينة الانطلاق)
        // بعد موعد الذهاب، مجدولة، وضمن مكاتب المستخدم.
        try
        {
            var fromCity = details.Trip.DestinationCity;
            var toCity = details.Trip.OriginCity;
            var after = details.Trip.DepartureAtUtc;
            var candidates = await _db.Trips.AsNoTracking()
                .Where(t => t.Id != id && t.Status == TripStatus.Scheduled && t.DepartureAtUtc > after
                            && t.OriginCity == fromCity && t.DestinationCity == toCity)
                .OrderBy(t => t.DepartureAtUtc).Take(40).ToListAsync(ct);
            if (!actor.SeesAllOffices)
                candidates = candidates.Where(t => actor.CanAccessOffice(t.OfficeId)).ToList();
            ViewData["ReturnTrips"] = candidates.Take(20).ToList();
            ViewData["RtError"] = null;
        }
        catch (Exception ex) { ViewData["ReturnTrips"] = new List<CodeBus.Core.Domain.Trip>(); ViewData["RtError"] = ex.GetBaseException().Message; }

        ViewData["Waitlist"] = await new SeatWaitlistService(_db, _audit, _clock).ListAsync(id, ct);
        ViewData["WaitlistWaiting"] = await new SeatWaitlistService(_db, _audit, _clock).WaitingCountAsync(id, ct);

        return View(new TripDetailsViewModel
        {
            Details = details,
            Booking = new BookSeatRequest { TripId = id, SeatNumber = seat is > 0 ? seat.Value : 0 },
            CanBook = Permissions.Has(actor.Role, Capability.BookTicket) && details.Trip.Status == TripStatus.Scheduled,
            CanCancel = Permissions.Has(actor.Role, Capability.CancelTicket),
            CanChangeStatus = Permissions.Has(actor.Role, Capability.ChangeTripStatus),
            Holds = await _holds.ActiveAsync(id, ct),
            OnlineHolds = await new CodeBus.Core.Services.OnlineBookingService(_db, _holds, _booking, _audit, _clock).ForTripAsync(id, ct),
            SeatDelegations = await new SeatMarketService(_db, _audit, _clock).ListAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct),
            SeatDelegationOffices = await _offices.ListAsync(true, ct),
            Costs = canSeeCosts ? await _trips.CostsAsync(actor, id, ct) : null,
            Staff = await _trips.StaffAccountAsync(actor, id, ct),
            CanSeeCosts = canSeeCosts,
            CompanyPhone = (await _settings.BrandAsync(ct)).Phone,
            Offices = await _offices.ListAsync(true, ct),
            StationGroups = await StationGroupsAsync(ct),
            BoardOptions = directionalStations.Board,
            AlightOptions = directionalStations.Alight,
            // البند ٦: مَن تأثّر بتغيير الموعد — يظهر في بطاقة أعلى صفحة الرحلة.
            ScheduleAffected = await _trips.ScheduleAffectedAsync(actor, id, ct)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCosts(int id, decimal driverPay, decimal supervisorPay,
        decimal? extDistanceKm = null, decimal? extConsumption = null, decimal? extDieselPrice = null,
        decimal? extTip = null, decimal? extCards = null, decimal? extAgentCommission = null,
        decimal? extMarginPercent = null, decimal? extSalePrice = null, bool? extRoundTrip = null,
        decimal? extDriverLodging = null, decimal? extSupervisorLodging = null, decimal? extParking = null,
        decimal? extGates = null, decimal? extPermits = null, decimal? extWaitHours = null, decimal? extWaitRate = null,
        int? extStayNights = null, string? extClientName = null, string? extClientPhone = null,
        string? extContractNo = null, decimal? extDeposit = null, decimal? extOtherCost = null,
        DateTime? extDepartedActual = null, DateTime? extReturnedActual = null,
        CancellationToken ct = default)
    {
        var result = await _trips.SaveCostsAsync(User.ToActor(Machine.Describe(HttpContext)), id, driverPay, supervisorPay, ct,
            extDistanceKm, extConsumption, extDieselPrice, extTip, extCards,
            extAgentCommission, extMarginPercent, extSalePrice, extRoundTrip,
            extDriverLodging, extSupervisorLodging, extParking, extGates, extPermits, extWaitHours, extWaitRate,
            extStayNights, extClientName, extClientPhone, extContractNo, extDeposit, extOtherCost,
            extDepartedActual, extReturnedActual);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم حفظ تكاليف الرحلة." : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Remit(RemitRequest model, CancellationToken ct)
    {
        var result = await _trips.RemitAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم تسجيل استلام {Fmt.Money(result.Value!.Amount)}."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id = model.TripId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LogTrip(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var details = await _trips.GetDetailsAsync(id, actor, ct);
        if (details is null) return NotFound();
        _audit.Log(actor, "تسجيل رحلة في السجل", "Trip", id.ToString(),
            $"{details.Trip.LineName} · {Fmt.Date(details.Trip.DepartureAtUtc)} · محصّل {Fmt.Money(details.Revenue)} · تذاكر {details.SoldCount}");
        TempData["Success"] = "تم تسجيل الرحلة في سجل التدقيق.";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>لقطة المقاعد والتذاكر للرحلة — تُستخدم للتحديث الفوري في كل الشاشات المفتوحة (طلب المالك: نفس الثانية).</summary>
    [RequireCapability(Capability.ViewTrips)]
    [HttpGet]
    public async Task<IActionResult> SeatsSnapshot(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var details = await _trips.GetDetailsAsync(id, actor, ct);
        if (details is null) return NotFound();
        var holds = await _holds.ActiveAsync(id, ct);
        var issued = details.Tickets.Where(t => t.Status == TicketStatus.Issued).ToList();
        // «لم يحضر» تذكرة مسافرة على رحلة انطلقت: تبقى في إيراد الرحلة وتحصيلها وفي خريطة المقاعد،
        // ولا تُعدّ ملغاة. تُفصل فقط عن الحجوزات القابلة للتعديل.
        var travelled = details.Tickets.Where(t => t.Status is TicketStatus.Issued or TicketStatus.NoShow).ToList();
        var departed = details.Trip.DepartureAtUtc <= _clock.UtcNow;
        var seatMap = Enumerable.Range(1, details.Trip.SeatCapacity).Select(n =>
        {
            var t = travelled.FirstOrDefault(x => x.SeatNumber == n);
            var h = holds.FirstOrDefault(x => x.SeatNumber == n);
            return new
            {
                seat = n,
                state = t is not null ? "sold" : h is not null ? "held" : "free",
                ticketId = t?.Id,
                passenger = t?.PassengerName,
                female = t?.IsFemale ?? false,
                heldBy = h?.PassengerName
            };
        }).ToList();
        // مجاميع الحجز: كل مقاعد الراكب معًا، حتى تعرض الشاشة «إلغاء الحجز كله: N تذاكر (المقاعد …)».
        var groupInfo = details.Tickets
            .Where(t => t.Status == TicketStatus.Issued)
            .GroupBy(t => t.Group ?? t.TicketNumber)
            .ToDictionary(g => g.Key, g => new
            {
                count = g.Count(),
                seats = "\u2066" + string.Join("، ", g.Select(x => x.SeatNumber).OrderBy(n => n)) + "\u2069",
                total = g.Sum(x => x.Price - x.Discount),
                paid = g.Sum(x => x.PaidAmount)
            });
        return Json(new
        {
            revision = CodeBus.Core.Data.CodeBusDbContext.Revision,
            capacity = details.Trip.SeatCapacity,
            sold = travelled.Count,
            free = details.Trip.SeatCapacity - travelled.Count - holds.Count,
            held = holds.Count,
            revenue = travelled.Sum(t => t.Price - t.Discount),
            collected = travelled.Sum(t => t.PaidAmount),
            departed = departed,
            tickets = details.Tickets.Select(t =>
            {
                var key = t.Group ?? t.TicketNumber;
                groupInfo.TryGetValue(key, out var gi);
                return new
                {
                    id = t.Id, number = t.TicketNumber, seat = t.SeatNumber, name = t.PassengerName,
                    phone = t.PassengerPhone, price = t.Price, paid = t.PaidAmount,
                    due = Math.Max(0m, t.Price - t.Discount - t.PaidAmount),
                    status = t.Status switch
                    {
                        TicketStatus.Issued => "issued",
                        TicketStatus.NoShow => "noshow",
                        _ => "cancelled"
                    },
                    issuedAt = Fmt.DateTime12(t.IssuedAtUtc),
                    count = gi?.count ?? 1,
                    seats = gi?.seats ?? ("\u2066" + t.SeatNumber + "\u2069"),
                    groupTotal = gi?.total ?? (t.Price - t.Discount),
                    groupPaid = gi?.paid ?? t.PaidAmount,
                    time = Fmt.Time12Of(t.BoardingTime, details.Trip.DepartureAtUtc),
                    board = Fmt.BoardingTime12(t.BoardingTime, details.Trip.DepartureAtUtc)
                };
            }),
            seats = seatMap
        });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Hold(int tripId, int seatNumber, string? passengerName, string? passengerPhone, int minutes, int count = 1, string? seats = null, CancellationToken ct = default)
    {
        if (count < 1) count = 1;
        if (count > 20) count = 20;
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var mins = minutes <= 0 ? HoldService.DefaultMinutes : minutes;
        var details = await _trips.GetDetailsAsync(tripId, User.ToActor(Machine.Describe(HttpContext)), ct);
        if (details is null) { TempData["Error"] = "الرحلة غير موجودة."; return RedirectToAction(nameof(Details), new { id = tripId }); }
        var taken = new HashSet<int>(details.Tickets.Where(t => t.Status == TicketStatus.Issued).Select(t => t.SeatNumber));
        foreach (var h in await _holds.ActiveAsync(tripId, ct)) taken.Add(h.SeatNumber);
        var free = Enumerable.Range(1, details.Trip.SeatCapacity).Where(n => !taken.Contains(n)).OrderBy(n => n).ToList();
        // المقاعد المختارة من الخريطة تُحجز كما هي (طلب المالك: تحديد متعدد في طلب واحد).
        var chosen = (seats ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, out var n) ? n : 0)
            .Where(n => n > 0 && n <= details.Trip.SeatCapacity)
            .Distinct()
            .ToList();
        List<int> targets;
        if (chosen.Count > 0)
        {
            targets = chosen.Where(n => free.Contains(n)).ToList();
            if (targets.Count == 0) { TempData["Error"] = "المقاعد المختارة لم تعد متاحة."; return RedirectToAction(nameof(Details), new { id = tripId }); }
            if (targets.Count < chosen.Count)
                TempData["Error"] = $"بعض المقاعد لم تعد متاحة: {string.Join("، ", chosen.Except(targets))}.";
        }
        else
        {
            if (seatNumber > 0) free = free.Where(n => n >= seatNumber).Concat(free.Where(n => n < seatNumber)).ToList();
            targets = free.Take(count).ToList();
        }
        if (targets.Count == 0) { TempData["Error"] = "لا توجد مقاعد متاحة لتثبيتها."; return RedirectToAction(nameof(Details), new { id = tripId }); }
        var done = new List<int>(); string? firstError = null;
        var sharedExpiry = DateTime.UtcNow.AddMinutes(mins);
        foreach (var seat in targets)
        {
            var result = await _holds.CreateAsync(tripId, seat, passengerName, passengerPhone, mins, actor, ct, sharedExpiry);
            if (result.Succeeded) done.Add(seat); else firstError ??= result.Error;
        }
        if (done.Count == 0) TempData["Error"] = firstError ?? "لم يُثبَّت أي مقعد.";
        else
        {
            TempData["Success"] = done.Count == 1
                ? $"تم حجز الكرسي {done[0]} مؤقتًا لمدة {mins} دقيقة."
                : $"تم تثبيت {done.Count} مقاعد مؤقتًا على الكراسي {string.Join("، ", done)} لمدة {mins} دقيقة.";
            if (targets.Count < count) TempData["Error"] = $"المتاح {targets.Count} مقعدًا فقط من أصل {count} مطلوبة.";
        }
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>تأكيد المقعد المثبَّت هاتفيًا: يصدر التذكرة ويحرّر التثبيت في اللحظة نفسها، ويرفض إن حُجز المقعد من جهاز آخر.</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmHold(int holdId, int tripId, decimal? paidAmount, string? payMethod,
        decimal? paidCash = null, decimal? paidWallet = null, decimal? paidInsta = null, decimal? paidSub = null,
        CancellationToken ct = default)
    {
        if (await _settings.IsSalesHoldAsync(ct))
        {
            TempData["Error"] = "البيع موقوف من الإدارة حاليًا، ولا يمكن إصدار تذاكر جديدة حتى يُرفع الإيقاف من الإعدادات.";
            return RedirectToAction(nameof(Details), new { id = tripId });
        }

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var hold = (await _holds.ActiveAsync(tripId, ct)).FirstOrDefault(h => h.Id == holdId);
        if (hold is null)
        {
            TempData["Error"] = "هذا التثبيت انتهى أو حُرِّر بالفعل، فلا يمكن تأكيده. ثبّت المقعد من جديد.";
            return RedirectToAction(nameof(Details), new { id = tripId });
        }

        var request = new BookSeatRequest
        {
            TripId = tripId,
            SeatNumber = hold.SeatNumber,
            PassengerName = hold.PassengerName,
            PassengerPhone = hold.PassengerPhone,
            PaidAmount = paidAmount,
            PayMethod = string.IsNullOrWhiteSpace(payMethod) ? "cash" : payMethod,
            // الخانات الأربع من نافذة التأكيد (طلب المالك 23 ديسمبر) — الخزينة تُسجَّل منها بطريقتها.
            PaidCash = paidCash,
            PaidWallet = paidWallet,
            PaidInsta = paidInsta,
            PaidSub = paidSub,
            Count = 1
        };

        var result = await _booking.BookManyAsync(request, actor, ct);
        if (!result.Succeeded || result.Value is null || result.Value.Count == 0)
        {
            var seat = hold.SeatNumber;
            var taken = (result.Error ?? "").Contains("الكرسي") || (result.Error ?? "").Contains("محجوز");
            var occupant = taken ? await _holds.OccupantInfoAsync(tripId, seat, ct) : null;
            TempData["Error"] = taken
                ? $"الكرسي {seat} حُجز من جهاز آخر{(string.IsNullOrWhiteSpace(occupant) ? "" : " — " + occupant)}. لم تُصدر تذكرة ولم يُحرَّر التثبيت؛ اختر مقعدًا غيره."
                : (result.Error ?? "تعذّر إصدار التذكرة.");
            return RedirectToAction(nameof(Details), new { id = tripId });
        }

        var ticket = result.Value[0];
        var released = await _holds.ReleaseAsync(holdId, actor, ct);
        // عيب ٣١ ديسمبر (أمر المالك): تأكيد المقعد من صفحة الرحلة كان يصدر التذكرة ويترك
        // الحجز الإلكتروني معلّقًا في قائمة «بانتظار الدفع». الآن يُغلق الحجز المعلّق لنفس
        // (الرحلة، المقعد) ويُربط بالتذكرة الصادرة، مع سطر تدقيق. لا تتغيّر أي قاعدة.
        try
        {
            var pending = await _db.OnlineBookings
                .Where(b => b.TripId == tripId && b.SeatNumber == ticket.SeatNumber
                            && (b.Status == "awaiting_payment" || b.Status == "paid_pending"))
                .OrderByDescending(b => b.Id)
                .FirstOrDefaultAsync(ct);
            if (pending is not null)
            {
                pending.Status = "confirmed";
                pending.TicketId = ticket.Id;
                pending.ConfirmedAtUtc = DateTime.UtcNow;
                pending.ConfirmedByUserId = actor.UserId;
                pending.ConfirmedBy = actor.UserName;
                await _db.SaveChangesAsync(ct);
                _audit.Log(actor, "تأكيد حجز إلكتروني", "OnlineBooking", pending.Id.ToString(),
                    $"أُكِّد من صفحة الرحلة — التذكرة {ticket.TicketNumber} · مقعد {ticket.SeatNumber}");
                await _db.SaveChangesAsync(ct);
            }
        }
        catch { }
        TempData["Success"] = released.Succeeded
            ? $"صدرت التذكرة {ticket.TicketNumber} للراكب {ticket.PassengerName} على الكرسي {ticket.SeatNumber} بمبلغ {Fmt.Money(ticket.Price - ticket.Discount)}، وحُرِّر التثبيت."
            : $"صدرت التذكرة {ticket.TicketNumber} على الكرسي {ticket.SeatNumber}، لكن تحرير التثبيت لم يتم: {released.Error}";
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>شاشة اختيار الرحلة الجديدة لنقل تذكرة (نفس الخط، قادمة، مجدولة).</summary>
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> MoveOptions(int ticketId, int tripId, bool guarantee = false, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return NotFound();
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!actor.CanAccessOffice(ticket.OfficeId)) return Forbid();
        ViewData["Ticket"] = ticket;
        ViewData["ReturnTripId"] = tripId;
        // ضمان التحويلة (قرار ٣١ ديسمبر): نقل راكب لم يلحق بالرحلة إلى رحلة قادمة، بسبب مكتوب.
        ViewData["Guarantee"] = guarantee;
        var options = await new TicketMoveService(_db, _audit, _clock).CandidatesAsync(ticketId, ct);
        return View(options);
    }


    /// <summary>قائمة انتظار المقاعد (قرار المالك ٢٥ ديسمبر): تسجيل راكب على رحلة — بالترتيب وبلا حذف.</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WaitlistAdd(int id, string? name, string? phone, int seats, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new SeatWaitlistService(_db, _audit, _clock)
            .AddAsync(actor, id, name, phone, seats <= 0 ? 1 : seats, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم تسجيل {result.Value!.PassengerName} في قائمة انتظار الرحلة."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WaitlistOffer(int id, int rowId, int seat, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new SeatWaitlistService(_db, _audit, _clock).OfferAsync(actor, rowId, seat, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"عُرض المقعد {seat} على {result.Value!.PassengerName}."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// نقل مقعد لمنتظر (أمر المالك ٢٦ ديسمبر): يُثبَّت المقعد له بنفس سلوك الحجز الهاتفي
    /// (مدة التثبيت من الإعدادات، تحرير يدوي، إصدار التذكرة من زر التأكيد)،
    /// ويُسجَّل في سجل التدقيق: من نقل، وأي مقعد، ومتى.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WaitlistHold(int id, int rowId, int seat, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var row = await _db.SeatWaitlists.FirstOrDefaultAsync(w => w.Id == rowId && w.TripId == id, ct);
        if (row is null)
        {
            TempData["Error"] = "سطر الانتظار غير موجود.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (!actor.CanAccessOffice(row.OfficeId))
        {
            TempData["Error"] = "هذا السطر يخص مكتبًا آخر.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (row.Status != SeatWaitlistService.Waiting && row.Status != SeatWaitlistService.Offered)
        {
            TempData["Error"] = "لا يمكن نقل مقعد لهذا السطر في حالته الحالية.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (seat < 1)
        {
            TempData["Error"] = "رقم المقعد غير صحيح.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var holdSetting = (await _settings.AllAsync(ct)).GetValueOrDefault(SettingsService.HoldMinutes, "15");
        var minutes = int.TryParse(holdSetting, out var mins) && mins > 0 ? mins : HoldService.DefaultMinutes;
        var hold = await _holds.CreateAsync(id, seat, row.PassengerName, row.PassengerPhone, minutes, actor, ct);
        if (!hold.Succeeded)
        {
            TempData["Error"] = hold.Error;
            return RedirectToAction(nameof(Details), new { id });
        }
        var when = _clock.UtcNow;
        row.OfferedSeat = seat;
        row.OfferedAtUtc = when;
        _audit.Log(actor, "نقل مقعد لمنتظر", "SeatWaitlist", row.Id.ToString(),
            $"{row.PassengerName} — المقعد {seat} على الرحلة {id} — نقله {actor.UserName} في {Fmt.DateTime12(when)} — تثبيت {minutes} دقيقة");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = $"ثُبِّت المقعد {seat} لـ{row.PassengerName} لمدة {minutes} دقيقة. أصدر التذكرة من زر «تأكيد المقعد» في جدول التثبيت.";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// نسخة JSON من نقل المقعد: تُستدعى من زر «نقل إلى مقعد» ليفتح نافذة البيع معبأة
    /// (أمر المالك ٢٦ ديسمبر). تُثبِّت المقعد أولًا بمهلة الحجز الهاتفي حتى لا يأخذه موظف آخر،
    /// وتُعيد رسالة عربية واضحة إن كان المقعد أُخذ بين العرض والفتح.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WaitlistHoldJson(int id, int rowId, int seat, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var row = await _db.SeatWaitlists.FirstOrDefaultAsync(w => w.Id == rowId && w.TripId == id, ct);
        if (row is null) return Json(new { ok = false, error = "سطر الانتظار غير موجود." });
        if (!actor.CanAccessOffice(row.OfficeId)) return Json(new { ok = false, error = "هذا السطر يخص مكتبًا آخر." });
        if (row.Status != SeatWaitlistService.Waiting && row.Status != SeatWaitlistService.Offered)
            return Json(new { ok = false, error = "لا يمكن نقل مقعد لهذا السطر في حالته الحالية." });
        if (seat < 1) return Json(new { ok = false, error = "رقم المقعد غير صحيح." });
        var holdSetting = (await _settings.AllAsync(ct)).GetValueOrDefault(SettingsService.HoldMinutes, "15");
        var minutes = int.TryParse(holdSetting, out var mins) && mins > 0 ? mins : HoldService.DefaultMinutes;
        var hold = await _holds.CreateAsync(id, seat, row.PassengerName, row.PassengerPhone, minutes, actor, ct);
        if (!hold.Succeeded)
            return Json(new { ok = false, error = $"المقعد {seat} لم يعد متاحًا — أخذه موظف آخر قبل لحظات. اختر مقعدًا آخر أو أعد العرض." });
        var when = _clock.UtcNow;
        row.OfferedSeat = seat;
        row.OfferedAtUtc = when;
        _audit.Log(actor, "نقل مقعد لمنتظر", "SeatWaitlist", row.Id.ToString(),
            $"{row.PassengerName} — المقعد {seat} على الرحلة {id} — نقله {actor.UserName} في {Fmt.DateTime12(when)} — فتح تذكرة بيع، تثبيت {minutes} دقيقة");
        await _db.SaveChangesAsync(ct);
        var created = await _holds.LatestForSeatAsync(id, seat, ct);
        return Json(new { ok = true, holdId = created?.Id ?? 0, minutes });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WaitlistCancel(int id, int rowId, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new SeatWaitlistService(_db, _audit, _clock).CancelAsync(actor, rowId, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُلغي سطر الانتظار (بقي في السجل)." : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>تغيير موعد التذكرة إلى رحلة أخرى على نفس الخط (قرار المالك ٢٥ ديسمبر) — بلا إلغاء وبلا إعادة شراء.</summary>
    /// <summary>ضمان التحويلة: نقل راكب لم يلحق برحلته إلى رحلة قادمة على نفس الخط — بسبب مكتوب في التدقيق.</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Guarantee(int ticketId, int newTripId, int tripId, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new TicketMoveService(_db, _audit, _clock)
            .MoveAsync(actor, ticketId, newTripId, ct, afterDeparture: true, guaranteeReason: reason);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"ضمان التحويلة: نُقلت التذكرة {result.Value!.OldNumber} إلى {result.Value.NewTripLine} — {Fmt.DateTime12(result.Value.NewDepartureUtc)} (كرسي {result.Value.NewSeat})"
              + (result.Value.Collected > 0 ? $"، وحُصِّل فرق {Fmt.Money(result.Value.Collected)}." : "، بلا فرق.")
            : result.Error;
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveTicket(int ticketId, int newTripId, int tripId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new TicketMoveService(_db, _audit, _clock).MoveAsync(actor, ticketId, newTripId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"نُقلت التذكرة: {result.Value!.OldNumber} (كرسي {result.Value.OldSeat}) ← {result.Value.NewNumber} (كرسي {result.Value.NewSeat}) على {result.Value.NewTripLine}، وحُرِّر المقعد القديم"
              + (result.Value.Collected > 0 ? $"، وحُصِّل فرق {Fmt.Money(result.Value.Collected)}." : ".")
            : result.Error;
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>سوق المقاعد: فتح كرسي محدد لمكتب آخر (قرار المالك ٢٥ ديسمبر) — من مكتب الرحلة.</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenSeat(int tripId, int seatNumber, int toOfficeId, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new SeatMarketService(_db, _audit, _clock).OpenAsync(actor, tripId, seatNumber, toOfficeId, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"فُتح الكرسي {seatNumber} لـ{result.Value!.ToOfficeName} — يبيعه هو، والمال كله له."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>
    /// فتح عدة كراسي لمكتب آخر في عملية واحدة (نص حر: 18،19 أو 18-22).
    /// يرد JSON لطلبات fetch فتُحدَّث الخريطة بلا إعادة تحميل، ويرد تحويلًا عاديًا لباقي الطلبات.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenSeats(int tripId, string? seats, int toOfficeId, string? note, CancellationToken ct)
    {
        var wantsJson = string.Equals(Request.Headers["X-Requested-With"], "fetch", StringComparison.OrdinalIgnoreCase)
                        || (Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase));

        async Task<IReadOnlyList<int>> FreeSeatsAsync()
        {
            var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
            if (trip is null) return Array.Empty<int>();
            var sold = await _db.Tickets.AsNoTracking()
                .Where(t => t.TripId == tripId && t.Status == TicketStatus.Issued)
                .Select(t => t.SeatNumber).ToListAsync(ct);
            var allocated = await _db.SeatAllocations.AsNoTracking()
                .Where(a => a.TripId == tripId).Select(a => a.SeatNumber).ToListAsync(ct);
            var open = await _db.SeatDelegations.AsNoTracking()
                .Where(d => d.TripId == tripId && d.Status == "open").Select(d => d.SeatNumber).ToListAsync(ct);
            var held = await new HoldService(_db, _audit, _clock).ActiveSeatsAsync(tripId, ct);
            var taken = new HashSet<int>(sold.Concat(allocated).Concat(open).Concat(held));
            return Enumerable.Range(1, trip.SeatCapacity).Where(n => !taken.Contains(n)).ToList();
        }

        var (list, error) = SeatMarketService.ParseSeats(seats);
        if (error is not null)
        {
            if (wantsJson) return Json(new { ok = false, message = error, free = await FreeSeatsAsync() });
            TempData["Error"] = error;
            return RedirectToAction(nameof(Details), new { id = tripId });
        }

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new SeatMarketService(_db, _audit, _clock).OpenManyAsync(actor, tripId, list, toOfficeId, note, ct);
        var message = result.Succeeded
            ? $"فُتح {result.Value!.Count} كرسيًا لـ{result.Value![0].ToOfficeName} في عملية واحدة: {string.Join("، ", result.Value!.Select(d => d.SeatNumber))} — يبيعها هو، والمال كله له."
            : result.Error ?? "تعذّر الفتح.";
        if (wantsJson)
            return Json(new { ok = result.Succeeded, message, opened = result.Succeeded ? result.Value!.Select(d => d.SeatNumber).ToList() : new List<int>(), free = await FreeSeatsAsync() });
        TempData[result.Succeeded ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>إعادة الكرسي لصاحبه بضغطة من المكتب الذي أُفتح له.</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReturnSeat(int delegationId, int tripId, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new SeatMarketService(_db, _audit, _clock).ReturnAsync(actor, delegationId, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "أُعيد الكرسي لصاحبه، وعادت حقوقه كاملة."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReleaseHold(int holdId, int tripId, CancellationToken ct)
    {
        var result = await _holds.ReleaseAsync(holdId, User.ToActor(Machine.Describe(HttpContext)), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تحرير الحجز المؤقت." : result.Error;
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>
    /// مقاعد العائلات/النساء (أمر المالك ٢٥ ديسمبر): شاشة تفعيل الخيار وتحديد أرقام المقاعد.
    /// مطفأ افتراضيًا، ولا يعمل إلا بتفعيل المالك أو المدير.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> FamilySeats(int id, CancellationToken ct)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (trip is null) return NotFound();
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!actor.CanAccessOffice(trip.OfficeId) && !actor.SeesAllOffices)
            return Forbid();
        ViewData["Seats"] = FamilySeatService.Parse(trip.FamilySeats);
        ViewData["Sold"] = await _db.SeatAllocations.AsNoTracking().Where(a => a.TripId == id)
            .Select(a => a.SeatNumber).ToListAsync(ct);
        return View(trip);
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetFamilySeats(int id, bool enabled, string? seats, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new FamilySeatService(_db, _clock, _audit).SetAsync(actor, id, enabled, seats, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"مقاعد العائلات/النساء: {r.Value}."
            : r.Error;
        return RedirectToAction(nameof(FamilySeats), new { id });
    }

    /// <summary>
    /// البند ١٨ (أمر المالك ٢٦ ديسمبر): حجز الذهاب والعودة معًا في خطوة واحدة من نفس الشاشة.
    /// </summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RoundTrip(int tripId, int seatNumber, int returnTripId, int returnSeat,
        string? passengerName, string? passengerPhone, decimal? paidCash, decimal? paidWallet, decimal? paidInsta,
        decimal? discount, string? payMethod, int? boardStationId, int? alightStationId, string? boardingTime,
        CancellationToken ct)
    {
        if (await _settings.IsSalesHoldAsync(ct))
        {
            TempData["Error"] = "البيع موقوف من الإدارة حاليًا، ولا يمكن إصدار تذاكر جديدة حتى يُرفع الإيقاف من الإعدادات.";
            return RedirectToAction(nameof(Details), new { id = tripId });
        }

        // المقاعد المؤقتة تُفحص على الرحلتين قبل البيع.
        foreach (var (tid, seat) in new[] { (tripId, seatNumber), (returnTripId, returnSeat) })
        {
            if (seat > 0 && await _holds.HasActiveAsync(tid, seat, ct))
            {
                TempData["Error"] = $"الكرسي {seat} عليه حجز مؤقت سارٍ، حرّره أولًا أو انتظر انتهاء مدته.";
                return RedirectToAction(nameof(Details), new { id = tripId });
            }
        }

        var request = new RoundTripRequest
        {
            Out = new BookSeatRequest
            {
                TripId = tripId, SeatNumber = seatNumber, PassengerName = passengerName ?? "", PassengerPhone = passengerPhone,
                PaidCash = paidCash, PaidWallet = paidWallet, PaidInsta = paidInsta, Discount = discount ?? 0m,
                PayMethod = payMethod, BoardStationId = boardStationId, AlightStationId = alightStationId,
                BoardingTime = boardingTime, Count = 1
            },
            Return = new BookSeatRequest
            {
                TripId = returnTripId, SeatNumber = returnSeat, PassengerName = passengerName ?? "", PassengerPhone = passengerPhone,
                Count = 1
            }
        };

        var result = await _booking.BookRoundTripAsync(request, User.ToActor(Machine.Describe(HttpContext)), ct);
        if (!result.Succeeded || result.Value is null)
            TempData["Error"] = result.Error;
        else
        {
            var r = result.Value;
            TempData["Success"] =
                $"حجز ذهاب وعودة: تذكرة الذهاب {r.OutTicket.TicketNumber} (كرسي {r.OutTicket.SeatNumber}) " +
                $"وتذكرة العودة {r.ReturnTicket.TicketNumber} (كرسي {r.ReturnTicket.SeatNumber}) — " +
                $"الإجمالي {Fmt.Money(r.TotalPrice)} والمدفوع {Fmt.Money(r.TotalPaid)}.";
            return RedirectToAction("View", "Tickets", new { id = r.OutTicket.Id });
        }
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Book([Bind(Prefix = "Booking")] BookSeatRequest model, string? idem, CancellationToken ct)
    {
        // إيقاف البيع: زر يوقفه المالك من الإعدادات فيتوقف إصدار التذاكر في كل المكاتب فورًا.
        if (await _settings.IsSalesHoldAsync(ct))
        {
            TempData["Error"] = "البيع موقوف من الإدارة حاليًا، ولا يمكن إصدار تذاكر جديدة حتى يُرفع الإيقاف من الإعدادات.";
            return RedirectToAction(nameof(Details), new { id = model.TripId });
        }

        // كل مقعد في العملية يُفحص مقابل الحجز المؤقت قبل البيع.
        var wanted = (model.SeatList ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x.Trim(), out var n) ? n : 0).Where(n => n > 0).ToList();
        if (wanted.Count == 0 && model.SeatNumber > 0) wanted.Add(model.SeatNumber);
        foreach (var seat in wanted)
        {
            if (await _holds.HasActiveAsync(model.TripId, seat, ct))
            {
                TempData["Error"] = $"الكرسي {seat} عليه حجز مؤقت سارٍ، حرّره أولًا أو انتظر انتهاء مدته.";
                return RedirectToAction(nameof(Details), new { id = model.TripId });
            }
        }

        // رقم العملية (قرار المالك ٣١ ديسمبر): الضغط مرتين أو إعادة المحاولة لا تُصدر تذكرة ثانية.
        var idemSvc = new CodeBus.Core.Services.IdempotencyService(_db);
        if (!await idemSvc.TryReserveAsync(idem, "sale", ct))
        {
            TempData["Error"] = "هذه العملية سُجّلت بالفعل — لم تُصدر تذكرة ثانية. راجع آخر تذكرة في الشاشة.";
            return RedirectToAction(nameof(Details), new { id = model.TripId });
        }

        var result = await _booking.BookManyAsync(model, User.ToActor(Machine.Describe(HttpContext)), ct);
        if (!result.Succeeded || result.Value is null)
        {
            await idemSvc.ReleaseAsync(idem, "sale", ct); // فشل البيع: يُسمح بإعادة المحاولة بنفس المفتاح
            TempData["Error"] = result.Error;
        }
        else if (result.Value.Count == 1)
        {
            var one = result.Value[0];
            TempData["Success"] = $"تم إصدار التذكرة {one.TicketNumber} للراكب {one.PassengerName} على الكرسي {one.SeatNumber} بمبلغ {Fmt.Money(one.Price - one.Discount)}.";
            // طلب المالك ٢٦ ديسمبر: بعد التأكيد تُفتح صفحة التذكرة نفسها حيث زر الإرسال (واتساب/PDF)،
            // بدل العودة إلى صفحة الرحلة فيبحث عن التذكرة.
            return RedirectToAction("View", "Tickets", new { id = one.Id });
        }
        else
        {
            var seats = string.Join("، ", result.Value.Select(t => t.SeatNumber));
            var total = result.Value.Sum(t => t.Price - t.Discount);
            TempData["Success"] = $"تم إصدار {result.Value.Count} تذاكر للراكب {result.Value[0].PassengerName} على الكراسي {seats} بإجمالي {Fmt.Money(total)}.";
        }

        return RedirectToAction(nameof(Details), new { id = model.TripId });
    }

    [RequireCapability(Capability.CancelTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int ticketId, int tripId, string? reason, CancellationToken ct)
    {
        // أمر المالك ٢٤ ديسمبر: عند تشغيل مفتاح «الإلغاء المدفوع يحتاج موافقة» يتحول الإلغاء إلى طلب
        // يمر على موافقة ثم صرف منفصل، ولا تُلغى التذكرة ولا يُردّ شيء الآن.
        var actorNow = User.ToActor(Machine.Describe(HttpContext));
        if (await _cancellations.NeedsApprovalAsync(ct))
        {
            var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
            if (ticket is not null && ticket.PaidAmount > 0 && ticket.Status != TicketStatus.Cancelled)
            {
                var req = await _cancellations.RequestAsync(actorNow, ticketId, reason, null, "cash", null, ct);
                TempData[req.Succeeded ? "Success" : "Error"] = req.Succeeded
                    ? $"سُجّل طلب إلغاء {req.Value!.Reference} — بانتظار موافقة المدير، والتذكرة سارية حتى الصرف."
                    : req.Error;
                return RedirectToAction(nameof(Details), new { id = tripId });
            }
        }
        // زر الإلغاء يُلغي الحجز كله (كل مقاعد الراكب) كما أمر المالك.
        var result = await _booking.CancelBookingAsync(ticketId, reason, User.ToActor(Machine.Describe(HttpContext)), ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else
        {
            var v = result.Value!;
            // بند ٨: إلغاء التذكرة حدث حسّاس — يُنبَّه المالك فورًا (داخل البرنامج).
            try
            {
                // الإشعار يُنسب لمكتب الرحلة، فلا يراه إلا المالك ومدير ذلك المكتب.
                int? eventOfficeId = null;
                try
                {
                    var db = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
                    eventOfficeId = await db.Trips.AsNoTracking().Where(t => t.Id == tripId).Select(t => (int?)t.OfficeId).FirstOrDefaultAsync(ct);
                }
                catch { }
                await HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.NotificationService>()
                    .RaiseAsync("cancel", $"إلغاء تذكرة {ticketId}",
                        $"رحلات: {v.Tickets} تذكرة · مقاعد: {v.Seats} · مبلغ مُرد: {Fmt.Money(v.Refund)} ج · بواسطة {User.Identity?.Name} · السبب: {(string.IsNullOrWhiteSpace(reason) ? "غير مذكور" : reason)}", eventOfficeId, ct);
            }
            catch { }
            TempData["Success"] = v.Tickets > 1
                ? $"أُلغي الحجز كله: {v.Tickets} تذاكر (المقاعد {v.Seats})، وعادت الكراسي إلى المتاح، ورُدّ {Fmt.Money(v.Refund)} من الخزينة."
                : $"تم إلغاء التذكرة، وأُعيد الكرسي إلى المتاح، ورُدّ {Fmt.Money(v.Refund)} من الخزينة"
                  + (v.Fee > 0 ? $" بعد رسم إلغاء {string.Join("/", v.FeePercents ?? new List<int>())}% قدره {Fmt.Money(v.Fee)}" : "") + ".";
        }

        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>تحويل عهدة بين موظفين في المكتب نفسه (طلب المالك ٢٤ ديسمبر) — لا يمسّ الخزينة.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EmployeeTransfer(int tripId, int fromUserId, int toUserId, decimal cash, decimal wallet, decimal insta,
        string? date, string? note, CancellationToken ct)
    {
        DateTime? when = null;
        if (!string.IsNullOrWhiteSpace(date) && DateTime.TryParse(date, out var d))
            when = Fmt.FromCairo(d.Date);
        var result = await _employeeTreasury.TransferBetweenEmployeesAsync(
            User.ToActor(Machine.Describe(HttpContext)), fromUserId, toUserId, cash, wallet, insta, when, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل التحويل بين الموظفين — إثبات {result.Value}."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    /// <summary>«لم يحضر» — يظهر في كشف الرحلة بعد ميعاد الانطلاق فقط، ويُطبَّق سياسة عدم الحضور.</summary>
    [RequireCapability(Capability.CancelTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> NoShow(int ticketId, int tripId, CancellationToken ct)
    {
        var result = await _booking.MarkNoShowAsync(ticketId, User.ToActor(Machine.Describe(HttpContext)), ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else
        {
            var v = result.Value!;
            TempData["Success"] = $"سُجّل عدم حضور تذكرة {v.TicketNumber} (كرسي {v.Seat}) — " +
                $"{RefundPolicyService.NoShowName(v.Policy)}" +
                (v.Refunded > 0 ? $"، ورُدّ {Fmt.Money(v.Refunded)} من الخزينة" : "") +
                (v.WrittenOff > 0 ? $"، وأُسقط متبقٍ {Fmt.Money(v.WrittenOff)}" : "") + ".";
        }
        return RedirectToAction(nameof(Details), new { id = tripId });
    }

    [RequireCapability(Capability.ChangeTripStatus)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeStatus(int id, TripStatus status, CancellationToken ct)
    {
        var result = await _trips.ChangeStatusAsync(User.ToActor(Machine.Describe(HttpContext)), id, status, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else TempData["Success"] = status == TripStatus.Cancelled
            ? "أُلغيت الرحلة. المال محفوظ: أي حركة مالية عليها أُضيف لها قيد عكسي في اليومية، والأصل باقٍ بلا محو."
            : $"تم تحديث حالة الرحلة إلى: {status.Ar()}.";

        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>كشف الركاب: قائمة ركاب الرحلة للقراءة والطباعة، كما في القديمة (manifest).</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Manifest(int? id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // القديمة تسرد آخر ٦٠ رحلة (ماضية وقادمة) لتُطبع قائمة ركاب أي رحلة، لا القادمة فقط.
        var officeScope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _db.Trips.AsNoTracking()
            .Where(t => officeScope == null || t.OfficeId == officeScope)
            .OrderByDescending(t => t.DepartureAtUtc)
            .Take(60)
            .ToListAsync(ct);
        // قاعدة المالك: المشرف يفتح كشف ركاب رحلته المسندة فقط (أمر main ٢٦ ديسمبر).
        if (actor.Role == CodeBus.Core.Domain.Role.Supervisor)
        {
            var mySupIds = await _db.Supervisors.AsNoTracking().Where(x => x.UserId == actor.UserId).Select(x => x.Id).ToListAsync(ct);
            if (mySupIds.Count > 0) all = all.Where(t => t.SupervisorId != null && mySupIds.Contains(t.SupervisorId.Value)).ToList();
            if (id is not null && all.All(t => t.Id != id))
                return RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح لك بعرض كشف هذه الرحلة", message = "كشف الركاب متاح لرحلة مسندة إليك فقط." });
        }
        var trip = id is null ? all.FirstOrDefault() : all.FirstOrDefault(t => t.Id == id) ?? all.FirstOrDefault();
        if (trip is null) return View(new ManifestViewModel { Trips = all });

        var tickets = await _booking.TripTicketsAsync(trip.Id, ct);
        var holds = await _holds.ActiveAsync(trip.Id, ct);
        var seats = tickets.Count(t => t.Status == CodeBus.Core.Domain.TicketStatus.Issued);
        var issued = tickets.Where(t => t.Status == CodeBus.Core.Domain.TicketStatus.Issued).OrderBy(t => t.SeatNumber).ToList();
        var stationNames = await _db.Stations.AsNoTracking().ToDictionaryAsync(st => st.Id, st => st.Name, ct);
        // ركاب كل محطة (أمر المالك ٣٠ ديسمبر): الصاعدون والنازلون على كل موقف بترتيب الخط،
        // والتذاكر بلا محطتين تُحسب من أول محطة إلى آخرها فلا يضيع راكب من العدّ.
        var ordered = await _db.Stations.AsNoTracking().Where(st => st.IsActive)
            .OrderBy(st => st.Order).ThenBy(st => st.Id).ToListAsync(ct);
        var used = issued.SelectMany(t => new[] { t.BoardStationId, t.AlightStationId })
            .Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        // محطات الخط = المحطات النشطة بترتيبها، فإن لم يكن للمحطة ترتيب تبقى في آخر القائمة.
        var lineStations = ordered;
        var wholeLine = issued.Count(t => t.BoardStationId is null && t.AlightStationId is null);
        var rows = new List<StationLoadRow>();
        var onboard = 0;
        foreach (var st in lineStations)
        {
            var board = issued.Count(t => t.BoardStationId == st.Id) + (st == lineStations.First() ? wholeLine : 0);
            var alight = issued.Count(t => t.AlightStationId == st.Id) + (st == lineStations.Last() ? wholeLine : 0);
            onboard += board - alight;
            rows.Add(new StationLoadRow(st.Name, board, alight, onboard, st.Time));
        }
        return View(new ManifestViewModel
        {
            Trips = all,
            Trip = trip,
            Tickets = issued,
            Holds = holds,
            Seats = trip.SeatCapacity,
            SoldCount = seats,
            StationNames = stationNames,
            StationLoads = rows,
            WholeLineTickets = wholeLine
        });
    }

    /// <summary>
    /// إعلان المحطة التالية (البند الألماني): محطات الرحلة بمواعيدها، المحطة التالية الآن،
    /// وركابها بأسمائهم ومقاعدهم مع زر واتساب لكل راكب. قراءة فقط — لا يرسل شيئًا من نفسه.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> StationBoard(int? id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeScope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _db.Trips.AsNoTracking()
            .Where(t => officeScope == null || t.OfficeId == officeScope)
            .Where(t => t.Status != TripStatus.Cancelled)
            .OrderByDescending(t => t.DepartureAtUtc)
            .Take(60)
            .ToListAsync(ct);
        var trip = id is null ? all.FirstOrDefault() : all.FirstOrDefault(t => t.Id == id) ?? all.FirstOrDefault();
        var board = trip is null ? null : await new NextStationService(_db, _clock).BoardAsync(actor, trip.Id, ct);
        return View(new StationBoardViewModel { Trips = all, Trip = trip, Board = board });
    }

    /// <summary>
    /// فاحص الجدول (البند الألماني، أمر main ٣١ ديسمبر): شاشة قراءة فقط تفحص جدول الرحلات وتُظهر التعارضات
    /// قبل وقوعها — نفس الحافلة أو السائق أو المشرف في رحلتين متقاطعتين، رحلة بلا سائق أو بلا حافلة،
    /// محطة نزول قبل الصعود في الوقت، رحلة مكررة، وموعد انطلاق في الماضي. لا تعدّل شيئًا ولا تحذف.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> ScheduleCheck(int days = 14, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var span = days <= 0 ? 14 : Math.Min(days, 90);
        var fromUtc = _clock.UtcNow.AddHours(-12);
        var toUtc = _clock.UtcNow.AddDays(span);
        var q = _db.Trips.AsNoTracking()
            // الرحلة المغلقة أو المكتملة لا تُنشئ تعارضًا: فاحص الجدول للحاضر والمستقبل فقط.
            .Where(t => t.Status != TripStatus.Cancelled && t.Status != TripStatus.Completed
                        && t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc <= toUtc);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(t => t.OfficeId == oid);
        var trips = await q.OrderBy(t => t.DepartureAtUtc).ToListAsync(ct);

        var stations = await _db.Stations.AsNoTracking().Select(s => new { s.Id, s.Name, s.Time }).ToListAsync(ct);
        var stById = stations.ToDictionary(s => s.Id);

        var rows = new List<CodeBus.Web.Models.ScheduleConflictRow>();
        void Add(string kind, string severity, CodeBus.Core.Domain.Trip t, string detail)
            => rows.Add(new CodeBus.Web.Models.ScheduleConflictRow(kind, severity, t.Id, t.Code, t.LineName,
                Fmt.DateTime12(t.DepartureAtUtc), detail));

        static int? Minutes(string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            var parts = v.Trim().Split(':');
            if (parts.Length < 2) return null;
            return int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) ? h * 60 + m : (int?)null;
        }

        DateTime End(CodeBus.Core.Domain.Trip t)
            => t.ArrivalAtUtc > t.DepartureAtUtc ? t.ArrivalAtUtc : t.DepartureAtUtc.AddHours(4);
        bool Overlap(CodeBus.Core.Domain.Trip a, CodeBus.Core.Domain.Trip b)
            => a.DepartureAtUtc < End(b) && b.DepartureAtUtc < End(a);

        foreach (var t in trips)
        {
            if (t.BusId is null && string.IsNullOrWhiteSpace(t.BusNumber))
                Add("بلا حافلة", "خطأ", t, "الرحلة بلا حافلة مسجَّلة — لا يمكن تسييرها.");
            if (t.DriverId is null)
                Add("بلا سائق", "خطأ", t, "الرحلة بلا سائق مسجَّل.");
            if (t.Status == TripStatus.Scheduled && t.DepartureAtUtc < _clock.UtcNow)
                Add("موعد في الماضي", "تنبيه", t, "موعد الانطلاق مضى والرحلة ما زالت مجدولة — تُغلق أو تُعدّل.");
        }

        for (var i = 0; i < trips.Count; i++)
        for (var j = i + 1; j < trips.Count; j++)
        {
            var a = trips[i];
            var b = trips[j];
            if (a.DepartureAtUtc.AddHours(6) < b.DepartureAtUtc) break;
            if (!Overlap(a, b)) continue;
            if (a.BusId is int ab && ab == b.BusId)
                Add("تعارض حافلة", "خطأ", b, $"نفس الحافلة ({a.BusNumber}) في رحلتين متقاطعتين مع {a.Code} — {Fmt.DateTime12(a.DepartureAtUtc)}.");
            if (a.DriverId is int ad && ad == b.DriverId)
                Add("تعارض سائق", "خطأ", b, $"نفس السائق في رحلتين متقاطعتين مع {a.Code} — {Fmt.DateTime12(a.DepartureAtUtc)}.");
            if (a.SupervisorId is int asv && asv == b.SupervisorId)
                Add("تعارض مشرف", "تنبيه", b, $"نفس المشرف في رحلتين متقاطعتين مع {a.Code} — {Fmt.DateTime12(a.DepartureAtUtc)}.");
            if (string.Equals(a.LineName, b.LineName, StringComparison.Ordinal) && a.DepartureAtUtc == b.DepartureAtUtc)
                Add("رحلة مكررة", "تنبيه", b, $"نفس الخط ونفس الموعد مع {a.Code}.");
        }

        // مواعيد المحطات الوسيطة داخل الرحلة نفسها: يجب أن تتصاعد.
        // (لا تُقارَن مواعيد جدول المحطات العام — فهي مواعيد محطة مستقلة لا مواعيد هذه الرحلة، ومقارنتها تُنتج إنذارات كاذبة.)
        foreach (var t in trips)
        {
            var raw = (t.IntermediateStationsJson ?? string.Empty).Trim();
            if (raw.Length == 0) continue;
            var points = raw.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Split('|'))
                .Where(p => p.Length >= 2)
                .Select(p => new { Name = p[0].Trim(), Min = Minutes(p[1]) })
                .Where(x => x.Min.HasValue)
                .ToList();
            for (var k = 1; k < points.Count; k++)
            {
                if (points[k].Min!.Value < points[k - 1].Min!.Value)
                    Add("مواعيد غير متصاعدة", "تنبيه", t,
                        $"المحطة الوسيطة «{points[k].Name}» موعدها قبل «{points[k - 1].Name}» — راجع ترتيب المواعيد.");
            }
        }

        return View(new CodeBus.Web.Models.ScheduleCheckViewModel
        {
            Rows = rows,
            Trips = trips.Count,
            Days = span,
            FromUtc = fromUtc,
            ToUtc = toUtc
        });
    }
}
