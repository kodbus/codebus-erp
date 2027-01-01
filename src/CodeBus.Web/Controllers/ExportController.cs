using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>تصدير CSV بترميز UTF-8 مع BOM ليفتح في Excel بعربية سليمة.</summary>
[Authorize]
public class ExportController : Controller
{
    private readonly TripService _trips;
    private readonly BookingService _booking;
    private readonly TreasuryService _treasury;

    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public ExportController(TripService trips, BookingService booking, TreasuryService treasury,
        CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _trips = trips;
        _booking = booking;
        _treasury = treasury;
        _db = db;
        _clock = clock;
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Trips(int? officeId, string? format = null, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var trips = await _trips.SearchAsync(new TripQuery { OfficeId = actor.SeesAllOffices ? officeId : actor.OfficeId }, actor, ct);
        var sold = await _trips.SoldCountsAsync(trips.Select(t => t.Id), ct);

        var headers = new[] { "الكود", "المكتب", "خط السير", "من", "إلى", "الانطلاق", "الحافلة", "السائق", "الكراسي", "المحجوز", "سعر التذكرة", "الحالة",
            "المسافة (كم)", "الاستهلاك (لتر/١٠٠كم)", "سعر اللتر", "وقود الرحلة", "أجرة السائق", "إكرامية", "كارتات", "مصروفات أخرى", "التكلفة الفعلية", "تكلفة الكيلومتر", "الإيراد", "الفرق" };
        // التكلفة الفعلية للرحلات الخارجية (طلب المالك ٢٦ ديسمبر) — تُحسب بنفس منطق شاشة الرحلة.
        var costs = new Dictionary<int, TripCosts>();
        foreach (var t in trips.Where(x => x.IsExternal))
            costs[t.Id] = await _trips.CostsAsync(actor, t.Id, ct);
        var rows = trips.Select(t =>
            {
                costs.TryGetValue(t.Id, out var cst);
                var ext = t.IsExternal && cst is not null;
                return new[]
                {
                    t.Code,
                    t.Office?.Name ?? "",
                    t.LineName,
                    t.OriginCity,
                    t.DestinationCity,
                    Fmt.DateTime12(t.DepartureAtUtc),
                    t.BusNumber,
                    t.Driver?.FullName ?? "",
                    t.SeatCapacity.ToString(),
                    (sold.TryGetValue(t.Id, out var c) ? c : 0).ToString(),
                    t.TicketPrice.ToString("0.00"),
                    t.Status.Ar(),
                    ext ? cst!.DistanceKm.ToString("0.##") : "",
                    ext ? cst!.ConsumptionL100.ToString("0.##") : "",
                    ext ? cst!.DieselPrice.ToString("0.##") : "",
                    ext ? (cst!.FuelFromFills ? cst!.FuelCost : cst!.FuelEstimate).ToString("0.00") : "",
                    ext ? cst!.DriverPay.ToString("0.00") : "",
                    ext ? cst!.Tip.ToString("0.00") : "",
                    ext ? cst!.Cards.ToString("0.00") : "",
                    ext ? cst!.OtherCost.ToString("0.00") : "",
                    ext ? cst!.TotalCost.ToString("0.00") : "",
                    ext ? cst!.CostPerKm.ToString("0.00") : "",
                    ext ? cst!.Revenue.ToString("0.00") : "",
                    ext ? cst!.Net.ToString("0.00") : ""
                };
            }).ToList();

        // أمر المالك ٢٥ ديسمبر: تصدير Excel لكل تقرير (ملف .xlsx حقيقي).
        if (string.Equals(format, "xls", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "excel", StringComparison.OrdinalIgnoreCase))
            return File(Excel.Build("الرحلات", headers, rows),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "trips.xlsx");

        return File(Csv.Build(headers, rows), "text/csv; charset=utf-8", "trips.csv");
    }

    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Tickets(int? officeId, int? tripId, string? format = null, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var tickets = await _booking.SearchTicketsAsync(scope, tripId, ct);
        // موظف الحجز يصدّر تذاكره هو فقط — لا تذاكر زملائه.
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer or Role.Accountant))
            tickets = tickets.Where(t => t.Ticket.IssuedByUserId == actor.UserId).ToList();

        var headers = new[] { "رقم التذكرة", "الكرسي", "الراكب", "الهاتف", "السعر", "الحالة", "وقت الإصدار", "الرحلة", "خط السير", "المكتب" };
        var rows = tickets.Select(t => new[]
            {
                t.Ticket.TicketNumber,
                t.Ticket.SeatNumber.ToString(),
                t.Ticket.PassengerName,
                t.Ticket.PassengerPhone ?? "",
                t.Ticket.Price.ToString("0.00"),
                t.Ticket.Status.Ar(),
                Fmt.DateTime12(t.Ticket.IssuedAtUtc),
                t.TripCode,
                t.LineName,
                t.OfficeName
            }).ToList();

        if (string.Equals(format, "xls", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "excel", StringComparison.OrdinalIgnoreCase))
            return File(Excel.Build("التذاكر", headers, rows),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "tickets.xlsx");

        return File(Csv.Build(headers, rows), "text/csv; charset=utf-8", "tickets.csv");
    }

    /// <summary>تقرير الموظفين: تصدير Excel (CSV يفتحه إكسل بعربية سليمة) وCSV.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Staff(string mode = "day", int? tripId = null, string? format = null, CancellationToken ct = default)
    {
        var db = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
        var clock = HttpContext.RequestServices.GetRequiredService<IAppClock>();
        var today = Fmt.ToCairo(clock.UtcNow).Date;
        DateTime? fromUtc = null, toUtc = null;
        switch (mode)
        {
            case "day": fromUtc = Fmt.FromCairo(today); toUtc = fromUtc.Value.AddDays(1); break;
            case "week": fromUtc = Fmt.FromCairo(today.AddDays(-6)); toUtc = Fmt.FromCairo(today.AddDays(1)); break;
            case "month": fromUtc = Fmt.FromCairo(new DateTime(today.Year, today.Month, 1)); toUtc = Fmt.FromCairo(new DateTime(today.Year, today.Month, 1).AddMonths(1)); break;
        }
        var tripsQuery = db.Trips.AsNoTracking().Where(t => t.Status != TripStatus.Cancelled);
        if (mode == "trip" && tripId is > 0) tripsQuery = tripsQuery.Where(t => t.Id == tripId.Value);
        if (mode == "trip" && tripId is null) tripsQuery = tripsQuery.Where(t => false);
        if (fromUtc is not null) tripsQuery = tripsQuery.Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc);
        var ids = await tripsQuery.Select(t => t.Id).ToListAsync(ct);
        var tickets = ids.Count == 0 ? new List<Ticket>() : await db.Tickets.AsNoTracking().Where(x => ids.Contains(x.TripId)).ToListAsync(ct);
        var users = await db.Users.AsNoTracking().Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
        var remits = await db.EmployeeRemittances.AsNoTracking().Where(r => ids.Contains(r.TripId)).ToListAsync(ct);
        string Name(int id) => users.FirstOrDefault(u => u.Id == id)?.FullName is { Length: > 0 } n ? n : "—";
        var rows = StaffReportBuilder.Build(tickets, remits, Name);
        var bytes = Csv.Build(
            new[] { "الموظف", "تذاكر", "ملغاة", "إجمالي مستحق", "حصّل نقدي", "حصّل محفظة", "حصّل إنستاباي", "إجمالي ما حصّله", "سلّم للمكتب", "رصيد عليه", "لم يقبضه من العملاء" },
            rows.Select(r => new[]
            {
                r.Name, r.Tickets.ToString(), r.Cancelled.ToString(), r.Due.ToString("0.00"),
                r.Cash.ToString("0.00"), r.Wallet.ToString("0.00"), r.Insta.ToString("0.00"),
                r.Collected.ToString("0.00"), r.Remitted.ToString("0.00"), r.Balance.ToString("0.00"),
                r.Uncollected.ToString("0.00")
            }));
        var name = $"staff-{mode}-{DateTime.Now:yyyyMMdd-HHmm}.csv";
        return File(bytes, "text/csv; charset=utf-8", name);
    }

    [RequireCapability(Capability.ViewTreasury)]
    /// <summary>
    /// تصدير كل البيانات (البند ٧٧): ملف ZIP فيه CSV لكل جدول أساسي، UTF-8 مع BOM ليفتح بالعربي في Excel.
    /// </summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> All(CancellationToken ct)
    {
        var sheets = await new CodeBus.Core.Services.FullExportService(_db).BuildAllAsync(ct);
        using var ms = new System.IO.MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            foreach (var sheet in sheets)
            {
                var entry = zip.CreateEntry(sheet.FileName, System.IO.Compression.CompressionLevel.Fastest);
                await using var es = entry.Open();
                await using var w = new System.IO.StreamWriter(es, new System.Text.UTF8Encoding(false));
                await w.WriteAsync(sheet.Csv);
            }
        }
        var stamp = CodeBus.Core.Services.Fmt.ToCairo(_clock.UtcNow).ToString("yyyyMMdd-HHmm");
        return File(ms.ToArray(), "application/zip", $"codebus-all-data-{stamp}.zip");
    }

    public async Task<IActionResult> Treasury(int? officeId, string? format = null, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var items = await _treasury.RecentAsync(5000, scope, ct);

        var headers = new[] { "الوقت", "النوع", "المبلغ", "البند", "البيان", "المرجع" };
        var rows = items.Select(t => new[]
            {
                Fmt.DateTime12(t.OccurredAtUtc),
                t.Direction.Ar(),
                t.Amount.ToString("0.00"),
                t.Category,
                t.Description,
                t.ReferenceNumber
            }).ToList();

        if (string.Equals(format, "xls", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "excel", StringComparison.OrdinalIgnoreCase))
            return File(Excel.Build("الخزينة", headers, rows),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "treasury.xlsx");

        return File(Csv.Build(headers, rows), "text/csv; charset=utf-8", "treasury.csv");
    }
}
