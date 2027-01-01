using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// الرحلات الخارجية شاشة مستقلة تمامًا (أمر المالك ٢٧ ديسمبر، رسالتا 272993325 و272997829):
/// قائمة خاصة بها وبياناتها (سعر الرحلة كاملة والتكلفة الفعلية والصافي)، ولا تظهر داخل شاشة
/// الرحلات العادية ولا تتشارك معها في شيء. الرحلات العادية تبقى كما هي بلا أي تغيير.
/// </summary>
[Authorize]
public class ExternalTripsController : Controller
{
    private readonly TripService _trips;
    private readonly OfficeService _offices;
    private readonly FleetService _fleet;
    private readonly SupervisorService _supervisors;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public ExternalTripsController(TripService trips, OfficeService offices, FleetService fleet, SupervisorService supervisors,
        CodeBus.Core.Data.CodeBusDbContext db)
    {
        _trips = trips; _offices = offices; _fleet = fleet; _supervisors = supervisors; _db = db;
    }

    /// <summary>
    /// إنشاء رحلة خارجية (أمر المالك ٢٧ ديسمبر): شاشة مستقلة بخانات الرحلة الخارجية وحدها —
    /// لا مقاعد ولا سعر مقعد ولا محطات وسيطة ولا تكرار ولا توزيع مكاتب.
    /// </summary>
    [RequireCapability(Capability.CreateTrip)]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer or Role.Accountant))
            return RedirectToAction("Denied", "Account", new { ReturnUrl = "/ExternalTrips/Create" });

        var offices = await _offices.ListAsync(true, ct);
        var officeId = actor.OfficeId ?? offices.FirstOrDefault()?.Id;
        return View(new ExternalTripCreateViewModel
        {
            // طلب المالك ٢٧ ديسمبر: من يرى كل المكاتب يرى كل الحافلات والسائقين والمشرفين — والمكتب للفاتورة لا للفلترة،
            // حتى لا يُحجب سجل بلا مكتب. المقيَّد بمكتب واحد يبقى على فلترة مكتبه.
            Buses = actor.SeesAllOffices
                ? (await _fleet.ListBusesAsync(actor, null, ct)).ToArray()
                : (await _fleet.ListBusesAsync(actor, officeId, ct)).Where(x => x.OfficeId <= 0 || x.OfficeId == officeId).ToArray(),
            Drivers = actor.SeesAllOffices
                ? (await _fleet.ListDriversAsync(actor, null, ct)).ToArray()
                : (await _fleet.ListDriversAsync(actor, officeId, ct)).Where(x => x.OfficeId <= 0 || x.OfficeId == officeId).ToArray(),
            Supervisors = actor.SeesAllOffices
                ? (await _supervisors.ListAsync(true, ct)).ToList()
                : (await _supervisors.ListAsync(true, ct)).Where(x => x.OfficeId == null || x.OfficeId == actor.OfficeId).ToList(),
            OfficeId = officeId,
            OfficeName = offices.FirstOrDefault(o => o.Id == officeId)?.Name ?? "—",
            Date = Fmt.DateInputValue(DateTime.UtcNow.AddDays(1)),
            Time = "08:00"
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.CreateTrip)]
    public async Task<IActionResult> Create(ExternalTripCreateRequest req, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer or Role.Accountant))
            return RedirectToAction("Denied", "Account", new { ReturnUrl = "/ExternalTrips/Create" });

        var offices = await _offices.ListAsync(true, ct);
        var officeId = actor.OfficeId ?? offices.FirstOrDefault()?.Id;
        if (officeId is null)
        {
            TempData["Error"] = "لا يوجد مكتب مسجَّل — أنشئ مكتبًا أولًا.";
            return RedirectToAction(nameof(Index));
        }

        var origin = (req.OriginCity ?? string.Empty).Trim();
        var dest = (req.DestinationCity ?? string.Empty).Trim();
        var line = origin.Length > 0 && dest.Length > 0 ? $"{origin} إلى {dest}" : "رحلة خارجية";

        var created = await _trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = line,
            OriginCity = origin,
            DestinationCity = dest,
            Date = req.Date ?? string.Empty,
            Time = req.Time ?? string.Empty,
            BusNumber = string.Empty,
            SeatCapacity = 0,          // الرحلة الخارجية بسعر رحلة كاملة: لا مقاعد
            TicketPrice = 0,
            Notes = req.Notes,
            OfficeId = officeId,
            BusId = req.BusId,
            DriverId = req.DriverId,
            SupervisorId = req.SupervisorId,
            DurationMinutes = req.DurationMinutes <= 0 ? 240 : req.DurationMinutes,
            IsExternal = true,
            ExtRoundTrip = req.RoundTrip,
            ExtAgentCommission = req.AgentCommission,
            ExtMarginPercent = req.MarginPercent,
            ExtSalePrice = req.SalePrice
        }, ct);

        if (!created.Succeeded || created.Value is null)
        {
            TempData["Error"] = created.Error;
            return RedirectToAction(nameof(Create));
        }

        var tripId = created.Value.Id;
        var saved = await _trips.SaveCostsAsync(actor, tripId, req.DriverPay, req.SupervisorPay, ct,
            req.DistanceKm, req.ConsumptionL100, req.DieselPrice, req.Tip, req.Cards,
            req.AgentCommission, req.MarginPercent, req.SalePrice, req.RoundTrip,
            req.DriverLodging, req.SupervisorLodging, req.Parking, req.Gates, req.Permits,
            req.WaitHours, req.WaitRate, req.StayNights, req.ClientName, req.ClientPhone,
            req.ContractNo, req.Deposit, req.OtherCost);
        if (!saved.Succeeded)
        {
            TempData["Error"] = "أُنشئت الرحلة، لكن حفظ بيانات الخارجية لم يكتمل: " + saved.Error;
            return RedirectToAction("Details", "Trips", new { id = tripId });
        }

        TempData["Success"] = "أُنشئت الرحلة الخارجية — التكلفة الفعلية والسعر المقترح محسوبان في شاشتها.";
        return RedirectToAction("Details", "Trips", new { id = tripId });
    }

    [RequireCapability(Capability.ViewTrips)]
    /// <summary>
    /// رابط دفع لرحلة خاصة/خارجية (أمر المالك ٤:٠٤ ص): يُنشئ رابط /pl/{token} بسعر بيع الرحلة.
    /// عرض رابط فقط — لا يمسّ منطق البيع أو التكلفة أو الحسابات.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PayLink(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var clock = HttpContext.RequestServices.GetRequiredService<IAppClock>();
        var audit = HttpContext.RequestServices.GetRequiredService<AuditService>();
        var t = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (t.OfficeId is int to && !actor.CanAccessOffice(to))
        {
            TempData["Error"] = "هذه الرحلة لمكتب آخر.";
            return RedirectToAction(nameof(Index));
        }
        var amount = t.ExtSalePrice ?? 0m;
        if (amount <= 0)
        {
            TempData["Error"] = "سعر بيع الرحلة غير محدد — اضبط السعر أولًا ليُنشأ رابط دفع.";
            return RedirectToAction(nameof(Index));
        }
        var r = await new CodeBus.Core.Services.PaymentLinkService(_db, clock, audit)
            .CreateFreeAsync(actor, t.OfficeId, t.ExtClientName, null, amount, null, ct);
        if (!r.Succeeded)
        {
            TempData["Error"] = r.Error;
            return RedirectToAction(nameof(Index));
        }
        TempData["PayLinkUrl"] = $"{Request.Scheme}://{Request.Host}/pl/{r.Value!.Token}";
        TempData["PayLinkPhone"] = t.ExtClientPhone ?? "";
        TempData["PayLinkClient"] = t.ExtClientName ?? "";
        TempData["PayLinkCode"] = t.Code;
        TempData["PayLinkDate"] = Fmt.DateTime12(t.DepartureAtUtc);
        // TempData هنا لا يُسلسل decimal — يُحفظ نصًا جاهزًا للعرض.
        TempData["PayLinkAmountText"] = CodeBus.Core.Services.Fmt.Money(r.Value.Amount);
        TempData["PayLinkOfficeId"] = t.OfficeId;
        TempData["Success"] = $"رابط دفع الرحلة {t.Code} جاهز بمبلغ {CodeBus.Core.Services.Fmt.Money(r.Value.Amount)} — صالح ٤٨ ساعة.";
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Index(string? q, int? status, int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // نفس قاعدة الحيّة: الرحلات الخارجية للمالك والمدير والمحاسب فقط.
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer or Role.Accountant))
            return RedirectToAction("Denied", "Account", new { ReturnUrl = "/ExternalTrips" });

        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;
        TripStatus? statusFilter = status is not null && Enum.IsDefined(typeof(TripStatus), status.Value)
            ? (TripStatus)status.Value : null;

        var trips = await _trips.SearchAsync(new TripQuery
        {
            Search = q,
            Status = statusFilter,
            OfficeId = effectiveOffice,
            External = true
        }, actor, ct);

        var sold = await _trips.SoldCountsAsync(trips.Select(t => t.Id), ct);
        var costs = new Dictionary<int, TripCosts>();
        foreach (var t in trips.Take(100))
        {
            try { costs[t.Id] = await _trips.CostsAsync(actor, t.Id, ct); }
            catch { /* رحلة لمكتب آخر: لا تُحسب */ }
        }

        return View(new ExternalTripsViewModel
        {
            Trips = trips,
            Sold = sold,
            Costs = costs,
            Offices = actor.SeesAllOffices ? await _offices.ListAsync(true, ct) : Array.Empty<Office>(),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            Search = q,
            Status = statusFilter,
            CanCreate = Permissions.Has(actor.Role, Capability.CreateTrip)
        });
    }
}
