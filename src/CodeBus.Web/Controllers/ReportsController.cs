using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using CodeBus.Web.Pdf;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
[RequireCapability(Capability.ViewTrips)]
public class ReportsController : Controller
{
    private readonly ReportService _reports;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly OfficeService _offices;
    private readonly TripService _trips;
    private readonly EntityReportService _entity;

    private readonly CodeBus.Core.Services.AgentService _agents;
    private readonly IAppClock _clock;
    private IAppClock _clockOfReports() => _clock;

    public ReportsController(ReportService reports, OfficeService offices, TripService trips,
        EntityReportService entity, CodeBus.Core.Data.CodeBusDbContext db, CodeBus.Core.Services.AgentService agents, IAppClock clock)
    {
        _agents = agents;
        _clock = clock;
        _entity = entity;
        _db = db;
        _reports = reports;
        _offices = offices;
        _trips = trips;
    }

    /// <summary>شاشة «التقارير» الشاملة كالقديمة (V.reports): تبويبات + مدى تاريخ + مؤشرات + رسم + جدول.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Overview(string? tab, string? from, string? to, int? officeId, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var today = Fmt.ToCairo(DateTime.UtcNow).Date;
        var fromDate = DateTime.TryParseExact(from ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var fd) ? fd : new DateTime(today.Year, today.Month, 1);
        var toDate = DateTime.TryParseExact(to ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var td) ? td : today;
        if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);

        Fmt.TryParseCairo(fromDate.ToString("yyyy-MM-dd"), "00:00", out var fromUtc);
        Fmt.TryParseCairo(toDate.AddDays(1).ToString("yyyy-MM-dd"), "00:00", out var toUtc);

        var q = _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.OccurredAtUtc >= fromUtc && t.OccurredAtUtc < toUtc && t.ReversedAtUtc == null);
        if (scope is not null) q = q.Where(t => t.OfficeId == scope);
        var rows = await q.Select(t => new { t.OccurredAtUtc, t.Direction, t.Amount, t.Category, t.TicketId, t.CashBoxId, t.OfficeId }).ToListAsync(ct);

        // طريقة الدفع: تُقرأ من التذكرة نفسها (حركات التذاكر)، وغيرها يُحسب نقديًا كما في القديمة.
        var ticketIds = rows.Where(r => r.TicketId != null).Select(r => r.TicketId!.Value).Distinct().ToList();
        var methods = ticketIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.Tickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id))
                .Select(t => new { t.Id, t.PayMethod }).ToDictionaryAsync(x => x.Id, x => x.PayMethod ?? "cash", ct);

        string MethodOf(int? ticketId) => ticketId is not null && methods.TryGetValue(ticketId.Value, out var m) ? (m == "insta" ? "insta" : m == "wallet" ? "wallet" : m == "sub" ? "sub" : "cash") : "cash";

        decimal cashIn = 0, cashOut = 0, nIn = 0, nOut = 0;
        var byKey = new Dictionary<string, CodeBus.Web.Models.ReportsOverviewViewModel.ItemMethodRow>();
        var daily = new Dictionary<string, (decimal In, decimal Out)>();
        foreach (var r in rows)
        {
            var isIn = r.Direction == LedgerDirection.In;
            var method = MethodOf(r.TicketId);
            var isCash = method == "cash";
            if (isIn) { if (isCash) cashIn += r.Amount; else nIn += r.Amount; }
            else { if (isCash) cashOut += r.Amount; else nOut += r.Amount; }

            var date = Fmt.ToCairo(r.OccurredAtUtc).ToString("yyyy-MM-dd");
            var d = daily.TryGetValue(date, out var cur) ? cur : (In: 0m, Out: 0m);
            daily[date] = isIn ? (d.In + r.Amount, d.Out) : (d.In, d.Out + r.Amount);

            var item = (r.Category ?? "").Split(" · ")[0];
            var key = item + "|" + method;
            var row = byKey.TryGetValue(key, out var existing) ? existing : new CodeBus.Web.Models.ReportsOverviewViewModel.ItemMethodRow(item, method, 0m, 0m);
            byKey[key] = isIn ? row with { In = row.In + r.Amount } : row with { Out = row.Out + r.Amount };
        }

        // رصيد الخزينة النقدي: كل الحركات حتى نهاية الفترة.
        var balRows = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.OccurredAtUtc < toUtc && t.ReversedAtUtc == null)
            .Select(t => new { t.Direction, t.Amount, t.TicketId }).ToListAsync(ct);
        var cashBalance = 0m;
        foreach (var b in balRows)
        {
            if (MethodOf(b.TicketId) != "cash") continue;
            cashBalance += b.Direction == LedgerDirection.In ? b.Amount : -b.Amount;
        }

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc && t.Status != TripStatus.Cancelled)
            .Select(t => new { t.Id, t.SeatCapacity }).ToListAsync(ct);
        var tripIds = trips.Select(t => t.Id).ToList();
        var soldCount = tripIds.Count == 0 ? 0 : await _db.Tickets.AsNoTracking()
            .Where(t => tripIds.Contains(t.TripId) && t.Status != TicketStatus.Cancelled).CountAsync(ct);
        var seatsTotal = trips.Sum(t => t.SeatCapacity);

        var days = new List<CodeBus.Web.Models.ReportsOverviewViewModel.DailyPoint>();
        var cursor = toDate;
        var guard = 0;
        while (cursor >= fromDate && guard++ < 31)
        {
            var key = cursor.ToString("yyyy-MM-dd");
            var v = daily.TryGetValue(key, out var d2) ? d2 : (In: 0m, Out: 0m);
            days.Insert(0, new CodeBus.Web.Models.ReportsOverviewViewModel.DailyPoint(key, v.In, v.Out));
            cursor = cursor.AddDays(-1);
        }

        // تبويبات المركز: تُحسب فقط عند طلب تبويبها، فلا تبطئ بقية التبويبات.
        var tabKey = string.IsNullOrWhiteSpace(tab) ? "sum" : tab!;

        // تبويب «الخزينة»: حركة الفترة لكل خزنة ولكل مكتب ولكل بند + أرصدة الخزائن الآن (قراءة فقط).
        var boxSvc = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.CashBoxService>();
        var boxLines = tabKey == "cash" ? await boxSvc.ListAsync(scope, false, ct) : Array.Empty<CodeBus.Core.Services.CashBoxService.CashBoxLine>();
        var officeList = tabKey == "cash" ? await _offices.ListAsync(true, ct) : Array.Empty<Office>();
        string OfficeName(int? id) => id is int oid && officeList.FirstOrDefault(o => o.Id == oid) is { } off ? off.Name : "غير موزّع";
        var boxPeriod = new Dictionary<int, (decimal In, decimal Out)>();
        var officePeriod = new Dictionary<string, (decimal In, decimal Out)>();
        var itemPeriod = new Dictionary<string, (decimal In, decimal Out)>();
        foreach (var r in tabKey == "cash" ? rows : new())
        {
            var isIn = r.Direction == LedgerDirection.In;
            if (r.CashBoxId is int bid)
            {
                var c = boxPeriod.TryGetValue(bid, out var cv) ? cv : (0m, 0m);
                boxPeriod[bid] = isIn ? (c.Item1 + r.Amount, c.Item2) : (c.Item1, c.Item2 + r.Amount);
            }
            var okey = OfficeName(r.OfficeId);
            var o = officePeriod.TryGetValue(okey, out var ov) ? ov : (0m, 0m);
            officePeriod[okey] = isIn ? (o.Item1 + r.Amount, o.Item2) : (o.Item1, o.Item2 + r.Amount);
            var itemName = (r.Category ?? "").Split(" · ")[0];
            if (string.IsNullOrWhiteSpace(itemName)) itemName = "غير مصنّف";
            var it = itemPeriod.TryGetValue(itemName, out var iv) ? iv : (0m, 0m);
            itemPeriod[itemName] = isIn ? (it.Item1 + r.Amount, it.Item2) : (it.Item1, it.Item2 + r.Amount);
        }
        var cashBoxRows = boxLines.Select(b =>
        {
            var per = boxPeriod.TryGetValue(b.Box.Id, out var bv) ? bv : (0m, 0m);
            return new CodeBus.Web.Models.ReportsOverviewViewModel.CashBoxRow(b.Box.Name, OfficeName(b.Box.OfficeId), b.Opening, per.Item1, per.Item2, b.Balance);
        }).ToList();

        // تبويب «العملاء»: يُستخدم نفس تقرير أعمار الديون الموجود في القوائم المالية (ReceivableAgeingAsync) بلا حساب ثانٍ.
        var stmts = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.FinancialStatementsService>();
        var ageing = tabKey == "cust"
            ? await stmts.ReceivableAgeingAsync(ct)
            : new CodeBus.Core.Services.FinancialStatementsService.Ageing(Array.Empty<CodeBus.Core.Services.FinancialStatementsService.AgeingBucket>(), 0m, 0);
        var customersCount = tabKey == "cust" ? await _db.Customers.AsNoTracking().CountAsync(ct) : 0;

        // تبويب «المخزون»: أرصدة قطع الغيار من نفس خدمة المخزن (PartService) + حركة الفترة.
        var partSvc = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.PartService>();
        var parts = tabKey == "stock" ? await partSvc.ListAsync(scope, ct) : Array.Empty<Part>();
        var stockMoves = tabKey == "stock" ? await _db.PartMoves.AsNoTracking().Where(m => m.AtUtc >= fromUtc && m.AtUtc < toUtc).CountAsync(ct) : 0;
        var stockRows = parts.Select(pp => new CodeBus.Web.Models.ReportsOverviewViewModel.StockRow(
            pp.Name, pp.Code ?? "", pp.Quantity, pp.MinQuantity, pp.UnitPrice,
            decimal.Round(pp.UnitPrice * pp.Quantity, 2), pp.Quantity <= pp.MinQuantity)).ToList();

        // تبويب «المرتبات»: تشغيلات المرتبات من نفس خدمة المرتبات (PayrollService.RunsAsync).
        var payrollSvc = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.PayrollService>();
        var runs = tabKey == "payroll" ? await payrollSvc.RunsAsync(ct) : Array.Empty<CodeBus.Core.Domain.PayrollRun>();
        var payrollRows = runs.Select(r => new CodeBus.Web.Models.ReportsOverviewViewModel.PayrollRow(
            r.Period, r.Status, r.Items.Count, r.TotalNet, r.ApprovedBy)).ToList();

        // تبويب «الصعود والنزول»: توزيع ركاب الفترة على محطات الصعود والنزول من التذاكر نفسها (قراءة فقط).
        var boardRows = new List<CodeBus.Web.Models.ReportsOverviewViewModel.StationRow>();
        var alightRows = new List<CodeBus.Web.Models.ReportsOverviewViewModel.StationRow>();
        var tripStationRows = new List<CodeBus.Web.Models.ReportsOverviewViewModel.TripStationsRow>();
        var boardingTickets = 0;
        if (tabKey == "stn")
        {
            var periodTrips = await _db.Trips.AsNoTracking()
                .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc && t.Status != TripStatus.Cancelled)
                .Select(t => new { t.Id, t.LineName, t.DepartureAtUtc }).ToListAsync(ct);
            var pIds = periodTrips.Select(t => t.Id).ToList();
            var pTickets = pIds.Count == 0
                ? new List<Ticket>()
                : await _db.Tickets.AsNoTracking().Where(x => pIds.Contains(x.TripId) && x.Status != TicketStatus.Cancelled).ToListAsync(ct);
            boardingTickets = pTickets.Count;
            var stations = await _db.Stations.AsNoTracking().Select(st => new { st.Id, st.Name }).ToListAsync(ct);
            string StName(int? id) => id is int sid && stations.FirstOrDefault(x => x.Id == sid) is { } st ? st.Name : "غير محددة";

            boardRows = pTickets.GroupBy(t => StName(t.BoardStationId))
                .Select(g => new CodeBus.Web.Models.ReportsOverviewViewModel.StationRow(
                    g.Key, g.Count(),
                    g.Select(t => t.BoardingTime).Where(x => !string.IsNullOrWhiteSpace(x)).OrderBy(x => x).FirstOrDefault(),
                    g.Select(t => t.BoardingTime).Where(x => !string.IsNullOrWhiteSpace(x)).OrderBy(x => x).LastOrDefault()))
                .OrderByDescending(r => r.Count).ToList();
            alightRows = pTickets.GroupBy(t => StName(t.AlightStationId))
                .Select(g => new CodeBus.Web.Models.ReportsOverviewViewModel.StationRow(g.Key, g.Count(), null, null))
                .OrderByDescending(r => r.Count).ToList();
            tripStationRows = periodTrips.OrderByDescending(t => t.DepartureAtUtc).Select(t =>
            {
                var mine = pTickets.Where(x => x.TripId == t.Id).ToList();
                string Top(Func<Ticket, int?> sel)
                {
                    var g = mine.GroupBy(x => StName(sel(x))).OrderByDescending(x => x.Count()).FirstOrDefault();
                    return g is null ? "—" : $"{g.Key} ({g.Count()})";
                }
                return new CodeBus.Web.Models.ReportsOverviewViewModel.TripStationsRow(
                    t.LineName, Fmt.DateTime12(t.DepartureAtUtc), mine.Count, Top(x => x.BoardStationId), Top(x => x.AlightStationId));
            }).ToList();
        }

        var model = new CodeBus.Web.Models.ReportsOverviewViewModel
        {
            Tab = string.IsNullOrWhiteSpace(tab) ? "sum" : tab!,
            From = fromDate.ToString("yyyy-MM-dd"),
            To = toDate.ToString("yyyy-MM-dd"),
            CashIn = cashIn,
            NonCashIn = nIn,
            CashOut = cashOut,
            NonCashOut = nOut,
            CashBalance = cashBalance,
            TripCount = trips.Count,
            PassengerCount = soldCount,
            OccupancyPercent = seatsTotal > 0 ? (int)Math.Round(soldCount * 100.0 / seatsTotal) : 0,
            Daily = days,
            DailyMax = Math.Max(1m, days.Count == 0 ? 1m : days.Max(d => Math.Max(d.In, d.Out))),
            ByItem = byKey.Values.OrderByDescending(v => v.In + v.Out).ToList(),
            CashBoxes = cashBoxRows,
            CashOffices = officePeriod.OrderByDescending(kv => kv.Value.In + kv.Value.Out)
                .Select(kv => new CodeBus.Web.Models.ReportsOverviewViewModel.NamedRow(kv.Key, kv.Value.In, kv.Value.Out)).ToList(),
            CashItems = itemPeriod.OrderByDescending(kv => kv.Value.In + kv.Value.Out)
                .Select(kv => new CodeBus.Web.Models.ReportsOverviewViewModel.NamedRow(kv.Key, kv.Value.In, kv.Value.Out)).ToList(),
            CashPeriodIn = rows.Where(r => r.Direction == LedgerDirection.In).Sum(r => r.Amount),
            CashPeriodOut = rows.Where(r => r.Direction != LedgerDirection.In).Sum(r => r.Amount),
            CashBoxesTotal = cashBoxRows.Sum(b => b.Balance),
            Ageing = ageing.Buckets.Select(b => new CodeBus.Web.Models.ReportsOverviewViewModel.AgeingRow(b.Label, b.Amount, b.Count)).ToList(),
            AgeingTotal = ageing.Total,
            AgeingCount = ageing.Count,
            CustomersCount = customersCount,
            Stock = stockRows,
            StockValue = stockRows.Sum(x => x.Value),
            StockCount = stockRows.Count,
            StockLowCount = stockRows.Count(x => x.Low),
            StockMovesInPeriod = stockMoves,
            Payroll = payrollRows,
            PayrollTotalNet = payrollRows.Sum(x => x.Net),
            BoardStations = boardRows,
            AlightStations = alightRows,
            TripStations = tripStationRows,
            BoardingTickets = boardingTickets,
            TotalIn = cashIn + nIn,
            TotalOut = cashOut + nOut
        };
        if (model.Tab == "trips")
            model = await BuildTripsAsync(model, scope, fromUtc, toUtc, ct);

        return View(model);
    }

    /// <summary>تبويب «الرحلات والأداء» — منقول من V.reports + repData في القديمة.</summary>
    private async Task<CodeBus.Web.Models.ReportsOverviewViewModel> BuildTripsAsync(
        CodeBus.Web.Models.ReportsOverviewViewModel model, int? scope, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var tripQuery = _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc && t.Status != TripStatus.Cancelled);
        if (scope is not null) tripQuery = tripQuery.Where(t => t.OfficeId == scope);
        var trips = await tripQuery.OrderBy(t => t.DepartureAtUtc).ToListAsync(ct);
        var ids = trips.Select(t => t.Id).ToList();

        var tickets = ids.Count == 0
            ? new List<CodeBus.Core.Domain.Ticket>()
            : await _db.Tickets.AsNoTracking().Where(t => ids.Contains(t.TripId)).ToListAsync(ct);
        var fuel = ids.Count == 0
            ? new List<CodeBus.Core.Domain.FuelLog>()
            : await _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null).Where(f => f.TripId != null && ids.Contains(f.TripId!.Value)).ToListAsync(ct);
        var expenses = ids.Count == 0
            ? new List<CodeBus.Core.Domain.Expense>()
            : await _db.Expenses.AsNoTracking().Where(e => e.TripId != null && ids.Contains(e.TripId!.Value) && e.ReversedAtUtc == null).ToListAsync(ct);

        // SQLite لا يجمع decimal داخل SQL، فالتحميل ثم الجمع في الذاكرة.
        var genList = await _db.Expenses.AsNoTracking()
            .Where(e => e.TripId == null && e.ReversedAtUtc == null && e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc)
            .Select(e => e.Amount).ToListAsync(ct);
        var genExpenses = genList.Sum();
        var maintList = await _db.BusMaintenances.AsNoTracking()
            .Where(m => m.Date >= fromUtc && m.Date < toUtc)
            .Select(m => m.Cost).ToListAsync(ct);
        var maintenance = maintList.Sum();

        var rows = new List<CodeBus.Web.Models.TripTab.TripRow>();
        decimal revTotal = 0m, costTotal = 0m, refunds = 0m;
        foreach (var trip in trips)
        {
            var mine = tickets.Where(t => t.TripId == trip.Id).ToList();
            var active = mine.Where(t => t.Status != TicketStatus.Cancelled).ToList();
            var revenue = active.Sum(t => t.PaidAmount);
            var fuelCost = fuel.Where(f => f.TripId == trip.Id).Sum(f => f.Cost);
            var wages = trip.DriverPay + trip.SupervisorPay;
            var other = expenses.Where(e => e.TripId == trip.Id).Sum(e => e.Amount);
            var bags = active.Sum(t => t.BagCount);
            var subs = active.Count(t => t.PayMethod == "sub");
            var refund = mine.Where(t => t.Status == TicketStatus.Cancelled).Sum(t => t.PaidAmount);
            revTotal += revenue;
            costTotal += fuelCost + wages + other;
            refunds += refund;
            rows.Add(new CodeBus.Web.Models.TripTab.TripRow(
                Fmt.ToCairo(trip.DepartureAtUtc).ToString("dd/MM/yyyy"), trip.LineName, active.Count, trip.SeatCapacity,
                bags, subs, revenue, fuelCost, wages, other));
        }

        CodeBus.Web.Models.TripTab.GroupRow Aggregate(IEnumerable<CodeBus.Core.Domain.Trip> group, string name, bool withWages)
        {
            var list = group.ToList();
            var gIds = list.Select(t => t.Id).ToList();
            var act = tickets.Where(t => gIds.Contains(t.TripId) && t.Status != TicketStatus.Cancelled).ToList();
            var rev = act.Sum(t => t.PaidAmount);
            var fu = fuel.Where(f => f.TripId != null && gIds.Contains(f.TripId!.Value)).Sum(f => f.Cost);
            var ex = expenses.Where(e => e.TripId != null && gIds.Contains(e.TripId!.Value)).Sum(e => e.Amount);
            var wages = withWages ? list.Sum(t => t.DriverPay + t.SupervisorPay) : 0m;
            return new CodeBus.Web.Models.TripTab.GroupRow(name, list.Count, act.Count, list.Sum(t => t.SeatCapacity),
                rev, fu + ex + wages, wages);
        }

        var driverNames = await _db.Drivers.AsNoTracking().Select(d => new { d.Id, d.FullName }).ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
        string DriverName(CodeBus.Core.Domain.Trip t)
            => t.DriverId is not null && driverNames.TryGetValue(t.DriverId.Value, out var n) && !string.IsNullOrWhiteSpace(n) ? n : "—";

        var byDriver = trips.GroupBy(DriverName).Select(g => Aggregate(g, g.Key, true)).OrderByDescending(g => g.Revenue).ToList();
        var bySup = trips.GroupBy(t => string.IsNullOrWhiteSpace(t.SupervisorName) ? "—" : t.SupervisorName!).Select(g => Aggregate(g, g.Key, true)).OrderByDescending(g => g.Revenue).ToList();
        var byRoute = trips.GroupBy(t => t.LineName).Select(g => Aggregate(g, g.Key, false)).OrderByDescending(g => g.Revenue).ToList();
        var byBus = trips.GroupBy(t => string.IsNullOrWhiteSpace(t.BusNumber) ? "—" : t.BusNumber).Select(g => Aggregate(g, g.Key, false)).OrderByDescending(g => g.Revenue).ToList();

        var pax = rows.Sum(r => r.Sold);
        var seats = rows.Sum(r => r.Seats);
        model.Trips = new CodeBus.Web.Models.TripTab
        {
            TripCount = rows.Count,
            PassengerCount = pax,
            OccupancyPercent = seats > 0 ? (int)Math.Round(pax * 100.0 / seats) : 0,
            Revenue = revTotal,
            Cost = costTotal,
            GeneralExpenses = genExpenses,
            Maintenance = maintenance,
            Refunds = refunds,
            Rows = rows,
            ByDriver = byDriver,
            BySupervisor = bySup,
            ByRoute = byRoute,
            ByBus = byBus
        };
        return model;
    }

    public async Task<IActionResult> Index(string type = "daily", int? officeId = null, string? date = null, string? from = null, string? to = null, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var offices = actor.SeesAllOffices ? await _offices.ListAsync(false, ct) : Array.Empty<Office>();
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;

        var cairoToday = Fmt.ToCairo(DateTime.UtcNow).Date;
        var model = new ReportsViewModel
        {
            Type = type,
            Offices = offices,
            OfficeId = scope,
            CanChooseOffice = actor.SeesAllOffices,
            Date = string.IsNullOrWhiteSpace(date) ? cairoToday.ToString("yyyy-MM-dd") : date!,
            From = string.IsNullOrWhiteSpace(from) ? cairoToday.AddDays(-7).ToString("yyyy-MM-dd") : from!,
            To = string.IsNullOrWhiteSpace(to) ? cairoToday.ToString("yyyy-MM-dd") : to!
        };

        if (type == "sales")
        {
            if (!Fmt.TryParseCairo(model.From, "00:00", out _) || !Fmt.TryParseCairo(model.To, "00:00", out _))
                model.Error = "تاريخ غير صحيح.";
            else
                model.Sales = await _reports.OfficeSalesAsync(actor, scope, DateTime.Parse(model.From), DateTime.Parse(model.To), ct);
        }
        else
        {
            if (!Fmt.TryParseCairo(model.Date, "00:00", out _))
                model.Error = "تاريخ غير صحيح.";
            else
            {
                model.Treasury = await _reports.DailyTreasuryAsync(actor, scope, DateTime.Parse(model.Date), ct);
                // البند ٨٢ — إيراد الشحن في التقارير: شحنات اليوم المسجَّلة (غير المبطلَة) وأجورها.
                if (Fmt.TryParseCairo(model.Date, "00:00", out var dayStart))
                    model.ShipmentRevenue = await _reports.ShipmentRevenueDayAsync(actor, scope, dayStart, ct);
            }
        }

        return View(model);
    }

    public async Task<IActionResult> Trip(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var statement = await _reports.TripStatementAsync(actor, id, ct);
        if (statement is null) return NotFound();
        return View(statement);
    }

    /// <summary>
    /// البند ١١ (أمر المالك ٣٠ ديسمبر): كشف ركاب لكل محطة على رحلة — من يصعد من كل محطة بترتيبها القياسي،
    /// مع محطة نزوله ومقعده. قراءة فقط: لا يكتب شيئًا ولا يمسّ أي مبلغ أو تذكرة.
    /// </summary>
    public async Task<IActionResult> StationManifest(int id, CancellationToken ct)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (trip is null) return NotFound();

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == id && t.Status != TicketStatus.Cancelled)
            .OrderBy(t => t.SeatNumber)
            .ToListAsync(ct);

        var stationIds = tickets.SelectMany(t => new[] { t.BoardStationId, t.AlightStationId })
            .Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var stations = await _db.Stations.AsNoTracking().Where(s => stationIds.Contains(s.Id)).ToListAsync(ct);
        var byId = stations.ToDictionary(s => s.Id, s => s.Name);

        // ترتيب المحطات القياسي للخط (نفس ترتيب شاشة الخطوط)، وما ليس في القائمة يُذيّل أبجديًا.
        // الاتجاه من الرحلة نفسها: قاهرة←صعيد أو صعيد←قاهرة، فلا يظهر الكشف بترتيب معكوس.
        // الاتجاه من الرحلة نفسها. وجهة مثل «أسيوط» ليست في قائمة محطات الصعيد المسماة، فيُستدل بالجهة
        // التي تنطلق منها الرحلة: انطلاق من القاهرة/الجيزة ⇒ قاهرة ← صعيد.
        var originKey = StationOrdering.Norm(trip.OriginCity);
        var cairoToSaid = StationOrdering.IsCairoToSaid(trip.OriginCity, trip.DestinationCity)
            || StationOrdering.IsCairo(trip.OriginCity)
            || originKey.Contains("قاهر") || originKey.Contains("جيزه");
        // محطة انطلاق الرحلة أولًا ومحطتها الأخيرة أخيرًا، وما بينهما بترتيب خط السير — لأن أسماء المدن
        // الكبرى (القاهرة/أسيوط) ليست ضمن قائمة المحطات المسمّاة فيخطّها الترتيب إلى آخر الجدول.
        var originKey2 = StationOrdering.Norm(trip.OriginCity);
        var destKey = StationOrdering.Norm(trip.DestinationCity);
        var routeList = StationOrdering.RouteFor(cairoToSaid);
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var ri = 0; ri < routeList.Count; ri++)
        {
            var k = StationOrdering.Norm(routeList[ri]);
            if (k.Length > 0) rank.TryAdd(k, ri);
        }
        int RankOf(Station st)
        {
            var k = StationOrdering.Norm(st.Name);
            if (k.Length > 0 && k == originKey2) return -1;
            if (k.Length > 0 && k == destKey) return 100000;
            return rank.TryGetValue(k, out var v) ? v : 9000;
        }
        var ordered = stations.OrderBy(RankOf).ThenBy(x => x.Name, StringComparer.Ordinal).Select(s => s.Id).ToList();
        var boarding = tickets
            .Where(t => t.BoardStationId is not null)
            .GroupBy(t => t.BoardStationId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rows = new List<StationManifestRow>();
        foreach (var sid in ordered)
            if (boarding.TryGetValue(sid, out var list))
                rows.Add(new StationManifestRow(byId.GetValueOrDefault(sid, "—"), list.Count,
                    list.Select(t => new StationManifestPassenger(t.SeatNumber, t.PassengerName,
                        t.TicketNumber, t.AlightStationId is int a ? byId.GetValueOrDefault(a, "—") : "—",
                        t.Price, t.PaidAmount, t.BoardedAtUtc is not null)).ToList()));
        // من بلا محطة صعود مسجّلة يظهر في سطر مستقل — لا يُخفى راكب.
        var noStation = tickets.Where(t => t.BoardStationId is null).ToList();
        if (noStation.Count > 0)
            rows.Add(new StationManifestRow("بلا محطة صعود مسجّلة", noStation.Count,
                noStation.Select(t => new StationManifestPassenger(t.SeatNumber, t.PassengerName,
                    t.TicketNumber, t.AlightStationId is int a2 ? byId.GetValueOrDefault(a2, "—") : "—",
                    t.Price, t.PaidAmount, t.BoardedAtUtc is not null)).ToList()));

        var model = new StationManifestModel(trip.Id, trip.Code, trip.DepartureAtUtc, trip.BusNumber,
            trip.LineName, rows, tickets.Count);
        return View(model);
    }

    /// <summary>سطر محطة في كشف الركاب (البند ١١).</summary>
    public sealed record StationManifestRow(string Station, int Count, IReadOnlyList<StationManifestPassenger> Passengers);

    /// <summary>راكب في كشف المحطة.</summary>
    public sealed record StationManifestPassenger(int Seat, string Name, string TicketNumber, string Alight, decimal Price, decimal Paid, bool Boarded);

    /// <summary>كشف ركاب رحلة بترتيب محطاتها.</summary>
    public sealed record StationManifestModel(int TripId, string TripCode, DateTime DepartureAtUtc, string BusNumber,
        string RouteName, IReadOnlyList<StationManifestRow> Rows, int TicketCount);

    [HttpGet]
    public async Task<IActionResult> DailyPdf(int? officeId, string? date, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var day = DateTime.TryParse(date, out var parsed) ? parsed : Fmt.ToCairo(DateTime.UtcNow).Date;
        var report = await _reports.DailyTreasuryAsync(actor, scope, day, ct);

        var rows = report.Items.Select(t => new[]
        {
            Fmt.Time12(t.OccurredAtUtc),
            t.Direction.Ar(),
            Fmt.Money(t.Amount),
            t.Category,
            t.Description,
            t.ReferenceNumber
        }).ToList();

        var pdf = CodeBusPdf.Report(
            "كشف خزينة يومي",
            Fmt.Date(report.DayStartUtc) + (report.Office is null ? " - كل المكاتب" : " - " + report.Office.Name),
            new (string, string)[]
            {
                ("الداخل", Fmt.Money(report.TotalIn)),
                ("الخارج", Fmt.Money(report.TotalOut)),
                ("الصافي", Fmt.Money(report.Balance)),
                ("عدد الحركات", Fmt.Int(report.Items.Count))
            },
            new[] { "الوقت", "النوع", "المبلغ", "البند", "البيان", "المرجع" },
            rows);

        return File(pdf, "application/pdf", $"treasury-{Fmt.DateInputValue(report.DayStartUtc)}.pdf");
    }

    [HttpGet]
    public async Task<IActionResult> SalesPdf(int? officeId, string? from, string? to, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var cairoToday = Fmt.ToCairo(DateTime.UtcNow).Date;
        var fromDate = DateTime.TryParse(from, out var f) ? f : cairoToday.AddDays(-7);
        var toDate = DateTime.TryParse(to, out var t) ? t : cairoToday;
        var report = await _reports.OfficeSalesAsync(actor, scope, fromDate, toDate, ct);

        var rows = report.ByDay.Select(d => new[]
        {
            Fmt.Date(Fmt.FromCairo(d.Day)),
            Fmt.Int(d.Count),
            Fmt.Money(d.Amount)
        }).ToList();

        var pdf = CodeBusPdf.Report(
            "كشف مبيعات المكتب",
            Fmt.Date(report.FromUtc) + " إلى " + Fmt.Date(report.ToUtc.AddDays(-1)) + (report.Office is null ? " - كل المكاتب" : " - " + report.Office.Name),
            new (string, string)[]
            {
                ("تذاكر صادرة", Fmt.Int(report.IssuedCount)),
                ("تذاكر ملغاة", Fmt.Int(report.CancelledCount)),
                ("إجمالي الإيراد", Fmt.Money(report.Revenue))
            },
            new[] { "اليوم", "عدد التذاكر", "الإيراد" },
            rows);

        return File(pdf, "application/pdf", "sales.pdf");
    }

    [HttpGet]
    public async Task<IActionResult> TripPdf(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var statement = await _reports.TripStatementAsync(actor, id, ct);
        if (statement is null) return NotFound();

        var rows = statement.Tickets.Select(t => new[]
        {
            t.SeatNumber.ToString(),
            t.TicketNumber,
            t.PassengerName,
            string.IsNullOrWhiteSpace(t.PassengerPhone) ? "—" : t.PassengerPhone!,
            Fmt.Money(t.Price),
            t.Status.Ar()
        }).ToList();

        var trip = statement.Trip;
        var pdf = CodeBusPdf.Report(
            "كشف رحلة",
            trip.Code + " - " + trip.LineName + " - " + Fmt.DateTime12(trip.DepartureAtUtc),
            new (string, string)[]
            {
                ("المكتب", trip.Office?.Name ?? "—"),
                ("الحافلة", trip.BusNumber),
                ("السائق", trip.Driver?.FullName ?? "—"),
                ("تذاكر صادرة", Fmt.Int(statement.IssuedCount)),
                ("الإيراد", Fmt.Money(statement.Revenue))
            },
            new[] { "الكرسي", "رقم التذكرة", "الراكب", "الهاتف", "السعر", "الحالة" },
            rows);

        return File(pdf, "application/pdf", $"trip-{trip.Code}.pdf");
    }

    /// <summary>تقرير الموظفين (staff): كم تذكرة وحصّل كل موظف حجز في الفترة — أرقام مالية، للمالك والمدير والمحاسب فقط.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Staff(string mode = "day", int? tripId = null, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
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
        if (mode == "trip" && tripId is > 0) tripsQuery = tripsQuery.Where(t => t.Id == tripId);
        if (fromUtc is not null) tripsQuery = tripsQuery.Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc);
        if (mode == "trip" && tripId is null) tripsQuery = tripsQuery.Where(t => false);
        var trips = await tripsQuery.OrderByDescending(t => t.DepartureAtUtc).Take(400).ToListAsync(ct);
        var ids = trips.Select(t => t.Id).ToList();

        var tickets = ids.Count == 0
            ? new List<Ticket>()
            : await db.Tickets.AsNoTracking().Where(x => ids.Contains(x.TripId)).ToListAsync(ct);
        var users = await db.Users.AsNoTracking().Select(u => new { u.Id, u.FullName, u.OfficeId }).ToListAsync(ct);
        var officeNames = await db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        // لا يُعرض بريد كاسم موظف: الاسم الحقيقي، وإلا اسم مكتبه، وإلا شرطة.
        string Name(int id)
        {
            var u = users.FirstOrDefault(x => x.Id == id);
            if (u is null) return "—";
            if (!string.IsNullOrWhiteSpace(u.FullName) && !u.FullName!.Contains('@')) return u.FullName!;
            if (u.OfficeId is int oid && officeNames.TryGetValue(oid, out var on)) return on;
            return "—";
        }

        var remits = ids.Count == 0
            ? new List<EmployeeRemittance>()
            : await db.EmployeeRemittances.AsNoTracking().Where(r => ids.Contains(r.TripId) && r.Kind == "t").ToListAsync(ct);

        var rows = StaffReportBuilder.Build(tickets, remits, Name);
        // تفصيل كل رحلة على حدة — القديمة تعرض بطاقة لكل رحلة فيها تذاكر.
        var perTrip = trips.Select(t => new StaffTripBlock
        {
            TripId = t.Id,
            LineName = t.LineName,
            DepartureAtUtc = t.DepartureAtUtc,
            Rows = StaffReportBuilder.Build(tickets.Where(x => x.TripId == t.Id), remits.Where(r => r.TripId == t.Id), Name)
        }).Where(b => b.Rows.Count > 0).ToList();

        // تفصيل الحصيلة بطريقة الدفع: من خانات التذكرة أولًا، ثم من الطريقة المسجلة للتذاكر القديمة.
        var liveTickets = tickets.Where(t => t.Status != TicketStatus.Cancelled).ToList();
        var byMethod = new Dictionary<string, decimal>();
        if (liveTickets.Sum(t => t.PaidCash) > 0) byMethod["cash"] = liveTickets.Sum(t => t.PaidCash);
        if (liveTickets.Sum(t => t.PaidWallet) > 0) byMethod["wallet"] = liveTickets.Sum(t => t.PaidWallet);
        if (liveTickets.Sum(t => t.PaidInsta) > 0) byMethod["insta"] = liveTickets.Sum(t => t.PaidInsta);
        if (liveTickets.Sum(t => t.PaidSub) > 0) byMethod["sub"] = liveTickets.Sum(t => t.PaidSub);
        foreach (var t in liveTickets.Where(x => x.PaidCash == 0 && x.PaidWallet == 0 && x.PaidInsta == 0 && x.PaidSub == 0 && !string.IsNullOrWhiteSpace(x.PayMethod)))
            byMethod[t.PayMethod!] = (byMethod.TryGetValue(t.PayMethod!, out var v) ? v : 0m) + t.PaidAmount;

        return View(new StaffReportViewModel
        {
            Mode = mode,
            TripId = tripId,
            Trips = trips,
            Rows = rows,
            TripCount = trips.Count,
            TicketCount = rows.Sum(r => r.Tickets),
            Due = rows.Sum(r => r.Due),
            Collected = rows.Sum(r => r.Collected),
            Remitted = rows.Sum(r => r.Remitted),
            ByMethod = byMethod,
            PerTrip = perTrip,
            HasPayMethodData = byMethod.Count > 0
        });
    }

    // ===== تقريرا الكيانات (أمر المالك ٢٤ ديسمبر): لكل مكتب ولكل حافلة، بالشهر أو بالسنة أو بمدى =====

    /// <summary>يحوّل اختيار الفترة (شهر · سنة مالية · من/إلى) إلى مدى تواريخ.</summary>
    private async Task<(DateTime From, DateTime To, string Label)> PeriodAsync(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var today = Fmt.ToCairo(DateTime.UtcNow).Date;
        var fiscalStart = await _entity.FiscalStartMonthAsync(ct);
        var m = string.IsNullOrWhiteSpace(mode) ? "month" : mode!.Trim();
        if (m == "year")
        {
            var y = int.TryParse(year, out var yy) ? yy : today.Year;
            var (f, t) = EntityReportService.FiscalYearRange(y, fiscalStart);
            return (f, t > today ? today : t, $"السنة المالية {y}");
        }
        if (m == "range")
        {
            var f = DateTime.TryParseExact(from ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var fd) ? fd : new DateTime(today.Year, today.Month, 1);
            var t = DateTime.TryParseExact(to ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var td) ? td : today;
            if (t < f) (f, t) = (t, f);
            return (f, t, $"من {f:yyyy-MM-dd} إلى {t:yyyy-MM-dd}");
        }
        var mm = string.IsNullOrWhiteSpace(month) ? today.ToString("yyyy-MM") : month!.Trim();
        if (!DateTime.TryParseExact(mm + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var start))
            start = new DateTime(today.Year, today.Month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        return (start, end > today ? today : end, $"شهر {ArabicMonthName(start)}");
    }

    private static string ArabicMonthName(DateTime d) => d.Month switch
    {
        1 => "يناير", 2 => "فبراير", 3 => "مارس", 4 => "أبريل", 5 => "مايو", 6 => "يونيو",
        7 => "يوليو", 8 => "أغسطس", 9 => "سبتمبر", 10 => "أكتوبر", 11 => "نوفمبر", _ => "ديسمبر"
    } + " " + d.Year;


    /// <summary>
    /// تقرير مخصص (أمر المالك ٢٥ ديسمبر): يختار المالك المصدر والأعمدة والفترة، ويصدّره CSV أو Excel.
    /// </summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Custom(string? source, string? from, string? to, string[]? cols,
        string? format, int? officeId, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clockOfReports().UtcNow).Date;
        DateTime Parse(string? s, DateTime fallback) =>
            DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : fallback;
        var fromDate = Parse(from, today.AddDays(-30));
        var toDate = Parse(to, today);
        if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var svc = new CustomReportService(_db);
        var result = await svc.BuildAsync(source, Fmt.FromCairo(fromDate.Date), Fmt.FromCairo(toDate.Date.AddDays(1)),
            cols, scope, ct);

        var srcKey = CustomReportService.Find(source)?.Key ?? CustomReportService.Sources[0].Key;
        var fileBase = "custom-" + srcKey + "-" + fromDate.ToString("yyyyMMdd") + "-" + toDate.ToString("yyyyMMdd");
        if (string.Equals(format, "xls", StringComparison.OrdinalIgnoreCase))
            return File(CodeBus.Core.Services.Excel.Build(result.SourceTitle, result.Columns.Select(c => c.Title),
                    result.Rows.Select(r => (IEnumerable<string?>)r)),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileBase + ".xlsx");
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
            return File(CodeBus.Core.Services.Csv.Build(result.Columns.Select(c => c.Title), result.Rows.Select(r => (IEnumerable<string?>)r)),
                "text/csv; charset=utf-8", fileBase + ".csv");

        ViewData["Sources"] = CustomReportService.Sources;
        ViewData["Source"] = srcKey;
        ViewData["From"] = fromDate.ToString("yyyy-MM-dd");
        ViewData["To"] = toDate.ToString("yyyy-MM-dd");
        ViewData["Selected"] = cols ?? Array.Empty<string>();
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        ViewData["OfficeId"] = scope;
        ViewData["CanChooseOffice"] = actor.SeesAllOffices;
        return View(result);
    }



    /// <summary>
    /// مجموع التحكم اليومي (قرار المالك ٣١ ديسمبر): يُحسب من حركات اليوم ويُقارن بالخزنة والوردية والقيود،
    /// ويظهر بشارة «مطابق» أو «فرق» مع الرقم. قراءة فقط، لا يكتب شيئًا.
    /// </summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> DailyControl(string? date, int? officeId, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clockOfReports().UtcNow).Date;
        var day = DateTime.TryParseExact((date ?? "").Trim(), "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d : today;
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var rows = await new DailyControlService(_db).BuildAsync(day, scope, ct);
        ViewData["Date"] = day.ToString("yyyy-MM-dd");
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        ViewData["OfficeId"] = scope;
        ViewData["CanChooseOffice"] = actor.SeesAllOffices;
        return View(rows);
    }

    /// <summary>ترتيب الخطوط بالأرباح (أمر المالك ٢٥ ديسمبر): إيراد التذاكر المحصَّل − مصروفات رحلات الخط.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> LinesProfit(string? from, string? to, int? officeId, string? format, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clockOfReports().UtcNow).Date;
        DateTime Parse(string? s, DateTime fallback) =>
            DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : fallback;
        var fromDate = Parse(from, today.AddDays(-30));
        var toDate = Parse(to, today);
        if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var svc = new LineProfitService(_db);
        var rows = await svc.BuildAsync(
            Fmt.FromCairo(fromDate.Date), Fmt.FromCairo(toDate.Date.AddDays(1)), scope, ct);
        // البند ٣٤: إيراد كل خط بحسب الوكيل — نفس الفترة ونفس نطاق المكتب.
        var agentRows = await svc.BuildByAgentAsync(
            Fmt.FromCairo(fromDate.Date), Fmt.FromCairo(toDate.Date.AddDays(1)), scope, ct);

        if (format is not null
            && (format.StartsWith("xls-agents", StringComparison.OrdinalIgnoreCase)
                || format.StartsWith("csv-agents", StringComparison.OrdinalIgnoreCase)))
        {
            var aHeaders = new[] { "الخط", "الوكيل", "التذاكر", "المحصَّل" };
            var aData = agentRows.Select(r => new[]
            {
                r.LineName, r.AgentName, r.Tickets.ToString(), r.Revenue.ToString("0.00")
            }).ToList();
            var aName = "revenue-line-agent-" + fromDate.ToString("yyyyMMdd") + "-" + toDate.ToString("yyyyMMdd");
            if (format.StartsWith("xls", StringComparison.OrdinalIgnoreCase))
                return File(CodeBus.Core.Services.Excel.Build("إيراد الخطوط بالوكيل", aHeaders, aData),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", aName + ".xlsx");
            return File(CodeBus.Core.Services.Csv.Build(aHeaders, aData), "text/csv; charset=utf-8", aName + ".csv");
        }
        var headers = new[] { "الخط", "الرحلات", "المقاعد", "المباع", "الإشغال %", "الإيراد المحصَّل", "المصروفات", "صافي الربح", "هامش %" };
        var data = rows.Select(r => new[]
        {
            r.LineName, r.Trips.ToString(), r.Seats.ToString(), r.Tickets.ToString(), r.OccupancyPercent.ToString("0.#"),
            r.Revenue.ToString("0.00"), r.Expenses.ToString("0.00"), r.Profit.ToString("0.00"), r.MarginPercent.ToString("0.#")
        }).ToList();
        var baseName = "lines-profit-" + fromDate.ToString("yyyyMMdd") + "-" + toDate.ToString("yyyyMMdd");
        if (string.Equals(format, "xls", StringComparison.OrdinalIgnoreCase))
            return File(CodeBus.Core.Services.Excel.Build("أرباح الخطوط", headers, data),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", baseName + ".xlsx");
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
            return File(CodeBus.Core.Services.Csv.Build(headers, data), "text/csv; charset=utf-8", baseName + ".csv");

        ViewData["From"] = fromDate.ToString("yyyy-MM-dd");
        ViewData["To"] = toDate.ToString("yyyy-MM-dd");
        ViewData["AgentRows"] = agentRows;
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        ViewData["OfficeId"] = scope;
        ViewData["CanChooseOffice"] = actor.SeesAllOffices;
        return View(rows);
    }

    /// <summary>
    /// ربحية الرحلات الخارجية (طلب المالك ٢٧ ديسمبر): لكل رحلة ولكل جهة ولكل وكيل —
    /// التكلفة الفعلية، سعر البيع المقترح، السعر المعتمد، الربح المتوقع، ربح الكيلومتر.
    /// عرض فقط، بلا أي كتابة.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> ExtProfit(string? from, string? to, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clockOfReports().UtcNow).Date;
        DateTime Parse(string? s, DateTime fallback) =>
            DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : fallback;
        var fromDate = Parse(from, today.AddDays(-90));
        var toDate = Parse(to, today.AddDays(30));
        if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var start = Fmt.FromCairo(fromDate.Date);
        var end = Fmt.FromCairo(toDate.Date.AddDays(1));
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.IsExternal && t.DepartureAtUtc >= start && t.DepartureAtUtc < end)
            .OrderByDescending(t => t.DepartureAtUtc).Take(500).ToListAsync(ct);

        var rows = new List<ExtProfitRow>();
        foreach (var t in trips)
        {
            if (!actor.CanAccessOffice(t.OfficeId)) continue;
            var c = await _trips.CostsAsync(actor, t.Id, ct);
            rows.Add(new ExtProfitRow(
                t.Id, t.Code, t.LineName, t.OriginCity, t.DestinationCity, Fmt.ToCairo(t.DepartureAtUtc),
                string.IsNullOrWhiteSpace(t.ExtClientName) ? "— بلا جهة —" : t.ExtClientName!.Trim(),
                t.ExtClientPhone, t.ExtContractNo, t.ExtRoundTrip,
                c.DistanceKm, c.TotalCost, c.SuggestedPrice, c.SalePrice, c.ExpectedProfit, c.Deposit, c.Remaining,
                c.DistanceKm > 0 ? decimal.Round(c.ExpectedProfit / c.DistanceKm, 2) : 0m,
                c.SalePrice - c.SuggestedPrice,
                t.ExtReturnedActualUtc is DateTime rt ? Fmt.ToCairo(rt) : null,
                t.ExtDepartedActualUtc is DateTime dp ? Fmt.ToCairo(dp) : null));
        }

        ViewData["From"] = fromDate.ToString("yyyy-MM-dd");
        ViewData["To"] = toDate.ToString("yyyy-MM-dd");
        return View(rows);
    }

    /// <summary>مؤشر التزام السائق (أمر المالك ٢٥ ديسمبر): نسبة الانطلاق في الموعد ومتوسط التأخير.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> DriverPunctuality(string? from, string? to, int? officeId, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clockOfReports().UtcNow).Date;
        DateTime Parse(string? s, DateTime fallback) =>
            DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : fallback;
        var fromDate = Parse(from, today.AddDays(-30));
        var toDate = Parse(to, today);
        if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var rows = await new DriverPunctualityService(_db).BuildAsync(
            Fmt.FromCairo(fromDate.Date), Fmt.FromCairo(toDate.Date.AddDays(1)), scope, DriverPunctualityService.DefaultGraceMinutes, ct);
        ViewData["From"] = fromDate.ToString("yyyy-MM-dd");
        ViewData["To"] = toDate.ToString("yyyy-MM-dd");
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        ViewData["OfficeId"] = scope;
        ViewData["CanChooseOffice"] = actor.SeesAllOffices;
        ViewData["Grace"] = DriverPunctualityService.DefaultGraceMinutes;
        return View(rows);
    }

    /// <summary>تقييمات الركاب (قرار المالك ٢٥ ديسمبر): متوسط لكل رحلة وسائق ومكتب + أسوأ الملاحظات — بلا أسماء ركاب.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Reviews(CancellationToken ct)
    {
        var svc = new ReviewService(_db, _clockOfReports());
        var summary = await svc.SummaryAsync(ct);
        // أمر المالك ٢٥ ديسمبر (251471656 + 251472857): اسم ورقم من قيّم/اشتكى للمالك والإدارة فقط.
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var showIdentity = actor.Role is Role.Owner or Role.Manager or Role.Trainer;
        ViewData["ShowIdentity"] = showIdentity;
        ViewData["Rows"] = showIdentity ? await svc.AdminRowsAsync(ct) : Array.Empty<ReviewService.AdminRow>();
        return View(summary);
    }

    /// <summary>«حركات بلا قيد» (قرار المالك ٢٥ ديسمبر): كل حركة خزينة بلا قيد مقابل — عرض فقط، لا تصحيح تلقائي.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Unposted(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effective = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var (rows, totals) = await new UnpostedService(_db).ListAsync(effective, ct);
        ViewData["OfficeId"] = effective;
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        ViewData["Totals"] = totals;
        return View(rows);
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Offices(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        var report = await _entity.OfficesAsync(f, t, ct);
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        ViewData["FiscalStart"] = await _entity.FiscalStartMonthAsync(ct);
        return View(report);
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Buses(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        var report = await _entity.BusesAsync(f, t, ct);
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        ViewData["FiscalStart"] = await _entity.FiscalStartMonthAsync(ct);
        return View(report);
    }

    /// <summary>المصروفات حسب التصنيف ثم حسب المكتب (حركات الخزينة الخارجة فقط).</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> ExpensesByCategory(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        var (categories, offices, total) = await _entity.ExpensesByCategoryAsync(f, t, ct);
        ViewData["Categories"] = categories;
        ViewData["Offices"] = offices;
        ViewData["Total"] = total;
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        return View();
    }

    /// <summary>تقرير المشتريات والموردين: فواتير المدة ومدفوعاتها والرصيد المستحق.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Purchases(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        ViewData["Rows"] = await _entity.PurchasesAsync(f, t, ct);
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        return View();
    }

    /// <summary>تقرير الاشتراكات: المبيع والاستخدام والحالة لكل مكتب.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Subscriptions(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        ViewData["Rows"] = await _entity.SubscriptionsAsync(f, t, ct);
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        return View();
    }

    /// <summary>تقرير عمولات الوكلاء: التذاكر المنسوبة، المستحق، المسوّى، المتبقي.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> AgentCommissions(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        var (rows, unattributed) = await _agents.CommissionReportAsync(f, t, ct);
        ViewData["Rows"] = rows;
        ViewData["Unattributed"] = unattributed;
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        ViewData["FromDate"] = f.ToString("yyyy-MM-dd");
        ViewData["ToDate"] = t.ToString("yyyy-MM-dd");
        return View();
    }

    /// <summary>تقرير الشيكات: الوارد والصادر بحسب الحالة وتاريخ الاستحقاق (قراءة فقط، بلا ترحيل).</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Cheques(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        var list = await _db.Cheques.AsNoTracking()
            .Where(c => c.DueDate >= f.Date && c.DueDate < t.Date.AddDays(1))
            .OrderBy(c => c.DueDate).ToListAsync(ct);
        ViewData["Rows"] = list;
        ViewData["Today"] = Fmt.ToCairo(DateTime.UtcNow).Date;
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        return View();
    }

    /// <summary>إشغال كل رحلة: المقاعد والمباع والمحجوز مؤقتًا والفارغ والإيراد ونسبة الإشغال.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Occupancy(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        ViewData["Rows"] = await _entity.OccupancyAsync(f, t, ct);
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        return View();
    }

    /// <summary>تقرير أداء السائقين: رحلات كل سائق ومقاعده ومباعه وإشغاله وإيراده وأجره.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Drivers(string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        var report = await _entity.DriversAsync(f, t, ct);
        ViewData["PeriodLabel"] = label;
        ViewData["Mode"] = mode ?? "month";
        ViewData["Month"] = month ?? f.ToString("yyyy-MM");
        ViewData["Year"] = year ?? f.Year.ToString();
        ViewData["From"] = from ?? f.ToString("yyyy-MM-dd");
        ViewData["To"] = to ?? t.ToString("yyyy-MM-dd");
        return View(report);
    }

    /// <summary>تصدير CSV للتقريرين — نفس الأرقام المعروضة على الشاشة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Export(string kind, string? mode, string? month, string? year, string? from, string? to, CancellationToken ct)
    {
        var (f, t, label) = await PeriodAsync(mode, month, year, from, to, ct);
        var sb = new System.Text.StringBuilder();
        if (string.Equals(kind, "buses", StringComparison.OrdinalIgnoreCase))
        {
            var r = await _entity.BusesAsync(f, t, ct);
            sb.AppendLine("الحافلة,إيراد التذاكر,إيراد الشحن,وقود,أجر السائق,أجر المشرف,صيانة,مصروفات الرحلة,إجمالي المصروفات,صافي الربح");
            foreach (var row in r.Rows) sb.AppendLine(Csv(row.Name, row.Revenue, row.ShipmentRevenue, row.Fuel, row.DriverPay, row.SupervisorPay, row.Maintenance, row.TripExpenses, row.Expenses, row.Net));
            if (r.Unallocated is { } u) sb.AppendLine(Csv(u.Name, u.Revenue, u.ShipmentRevenue, u.Fuel, u.DriverPay, u.SupervisorPay, u.Maintenance, u.TripExpenses, u.Expenses, u.Net));
            sb.AppendLine(Csv("الإجمالي",
                r.Rows.Sum(x => x.Revenue) + (r.Unallocated?.Revenue ?? 0),
                r.Rows.Sum(x => x.ShipmentRevenue) + (r.Unallocated?.ShipmentRevenue ?? 0),
                r.Rows.Sum(x => x.Fuel), r.Rows.Sum(x => x.DriverPay), r.Rows.Sum(x => x.SupervisorPay),
                r.Rows.Sum(x => x.Maintenance), r.Rows.Sum(x => x.TripExpenses),
                r.Rows.Sum(x => x.Expenses) + (r.Unallocated?.Expenses ?? 0),
                r.Rows.Sum(x => x.Net) + (r.Unallocated?.Net ?? 0)));
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"buses-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        if (string.Equals(kind, "occupancy", StringComparison.OrdinalIgnoreCase))
        {
            var rows = await _entity.OccupancyAsync(f, t, ct);
            sb.AppendLine("التحرك,الخط,الحافلة,السائق,مقاعد,مباع,محجوز مؤقتًا,فارغ,نسبة الإشغال,الإيراد");
            foreach (var r in rows)
                sb.AppendLine($"{Esc(r.When)},{Esc(r.Line)},{Esc(r.Bus)},{Esc(r.Driver)},{r.Seats},{r.Sold},{r.Held},{r.Empty},{r.Occupancy}%,{Money(r.Revenue)}");
            var seats = rows.Sum(r => r.Seats); var sold = rows.Sum(r => r.Sold);
            sb.AppendLine($"{Esc("الإجمالي")},,,,{seats},{sold},{rows.Sum(r => r.Held)},{rows.Sum(r => r.Empty)},{(seats > 0 ? (int)Math.Round(sold * 100.0 / seats) : 0)}%,{Money(rows.Sum(r => r.Revenue))}");
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"occupancy-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        if (string.Equals(kind, "cheques", StringComparison.OrdinalIgnoreCase))
        {
            var list = await _db.Cheques.AsNoTracking()
                .Where(c => c.DueDate >= f.Date && c.DueDate < t.Date.AddDays(1))
                .OrderBy(c => c.DueDate).ToListAsync(ct);
            sb.AppendLine("الاستحقاق,الاتجاه,الطرف,البنك,الرقم,المبلغ,الحالة");
            foreach (var c in list)
                sb.AppendLine($"{c.DueDate:yyyy-MM-dd},{Esc(CodeBus.Core.Domain.Cheque.DirectionName(c.Direction))},{Esc(c.Party)},{Esc(c.BankName)},{Esc(c.Number)},{Money(c.Amount)},{Esc(CodeBus.Core.Domain.Cheque.StatusName(c.Status))}");
            sb.AppendLine($"{Esc("الإجمالي")},,,,,{Money(list.Sum(c => c.Amount))},");
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"cheques-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        if (string.Equals(kind, "purchases", StringComparison.OrdinalIgnoreCase))
        {
            var rows = await _entity.PurchasesAsync(f, t, ct);
            sb.AppendLine("المورد,فواتير المدة,قيمة الفواتير,مدفوعات المدة,الرصيد المستحق");
            foreach (var r in rows)
                sb.AppendLine($"{Esc(r.Name)},{r.Invoices},{Money(r.Invoiced)},{Money(r.PaidInPeriod)},{Money(r.Balance)}");
            sb.AppendLine($"{Esc("الإجمالي")},{rows.Sum(r => r.Invoices)},{Money(rows.Sum(r => r.Invoiced))},{Money(rows.Sum(r => r.PaidInPeriod))},{Money(rows.Sum(r => r.Balance))}");
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"purchases-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        if (string.Equals(kind, "subscriptions", StringComparison.OrdinalIgnoreCase))
        {
            var rows = await _entity.SubscriptionsAsync(f, t, ct);
            sb.AppendLine("المكتب,مبيع المدة,إيراد المدة,نشط,ينتهي خلال ٧ أيام,منتهٍ,مستنفد,ملغى,مرتجع,رحلات مستخدمة,إجمالي الرحلات");
            foreach (var r in rows)
                sb.AppendLine($"{Esc(r.Office)},{r.Sold},{Money(r.Revenue)},{r.Active},{r.ExpiringSoon},{r.Expired},{r.Exhausted},{r.Cancelled},{Money(r.Refunded)},{r.TripsUsed},{r.TripsTotal}");
            sb.AppendLine($"{Esc("الإجمالي")},{rows.Sum(r => r.Sold)},{Money(rows.Sum(r => r.Revenue))},{rows.Sum(r => r.Active)},{rows.Sum(r => r.ExpiringSoon)},{rows.Sum(r => r.Expired)},{rows.Sum(r => r.Exhausted)},{rows.Sum(r => r.Cancelled)},{Money(rows.Sum(r => r.Refunded))},{rows.Sum(r => r.TripsUsed)},{rows.Sum(r => r.TripsTotal)}");
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"subscriptions-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        if (string.Equals(kind, "expenses", StringComparison.OrdinalIgnoreCase))
        {
            var (cats, offs, total) = await _entity.ExpensesByCategoryAsync(f, t, ct);
            sb.AppendLine("القسم,البند,المبلغ,العدد,النسبة");
            foreach (var c in cats)
                sb.AppendLine($"{Esc("تصنيف")},{Esc(c.Category)},{Money(c.Amount)},{c.Count},{c.SharePercent}%");
            foreach (var o in offs)
                sb.AppendLine($"{Esc("مكتب")},{Esc(o.Office)},{Money(o.Amount)},,{Esc("أكبر تصنيف: " + o.TopCategory)}");
            sb.AppendLine($"{Esc("الإجمالي")},,{Money(total)},,");
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"expenses-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        if (string.Equals(kind, "agents", StringComparison.OrdinalIgnoreCase))
        {
            var (rows, unattributed) = await _agents.CommissionReportAsync(f, t, ct);
            sb.AppendLine("الوكيل,التذاكر,عمولة التذكرة,المستحق,المسوّى,المتبقي,تسويات مفتوحة");
            foreach (var row in rows)
                sb.AppendLine($"{Esc(row.Name)},{row.Tickets},{Money(row.PerTicket)},{Money(row.Earned)},{Money(row.Settled)},{Money(row.Outstanding)},{row.OpenSettlements}");
            sb.AppendLine($"{Esc("الإجمالي")},{rows.Sum(x => x.Tickets)},,{Money(rows.Sum(x => x.Earned))},{Money(rows.Sum(x => x.Settled))},{Money(rows.Sum(x => x.Outstanding))},{rows.Sum(x => x.OpenSettlements)}");
            sb.AppendLine($"{Esc("تذاكر بلا وكيل")},{unattributed}");
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"agent-commissions-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        if (string.Equals(kind, "drivers", StringComparison.OrdinalIgnoreCase))
        {
            var d = await _entity.DriversAsync(f, t, ct);
            sb.AppendLine("السائق,الهاتف,الرحلات,المقاعد,المباع,نسبة الإشغال,الإيراد,الأجر");
            foreach (var row in d.Rows)
                sb.AppendLine($"{Esc(row.Name)},{Esc(row.Phone)},{row.Trips},{row.Seats},{row.Sold},{row.Occupancy}%,{Money(row.Revenue)},{Money(row.Pay)}");
            if (d.Unallocated is { } ud)
                sb.AppendLine($"{Esc(ud.Name)},{Esc(ud.Phone)},{ud.Trips},{ud.Seats},{ud.Sold},{ud.Occupancy}%,{Money(ud.Revenue)},{Money(ud.Pay)}");
            var allSeats = d.Rows.Sum(x => x.Seats) + (d.Unallocated?.Seats ?? 0);
            var allSold = d.Rows.Sum(x => x.Sold) + (d.Unallocated?.Sold ?? 0);
            sb.AppendLine($"{Esc("الإجمالي")},,{d.Rows.Sum(x => x.Trips) + (d.Unallocated?.Trips ?? 0)},{allSeats},{allSold},{(allSeats > 0 ? (int)Math.Round(allSold * 100.0 / allSeats) : 0)}%,{Money(d.Rows.Sum(x => x.Revenue) + (d.Unallocated?.Revenue ?? 0))},{Money(d.Rows.Sum(x => x.Pay) + (d.Unallocated?.Pay ?? 0))}");
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"drivers-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        }
        // تصدير مركز التقارير: يصدّر التبويب المعروض نفسه من نفس مصادره (mode = اسم التبويب).
        if (string.Equals(kind, "center", StringComparison.OrdinalIgnoreCase))
        {
            var tabX = string.IsNullOrWhiteSpace(mode) ? "sum" : mode!.Trim();
            var actorX = User.ToActor(Machine.Describe(HttpContext));
            var scopeX = actorX.SeesAllOffices ? (int?)null : actorX.OfficeId;
            var fromX = Fmt.FromCairo(f);
            var toX = Fmt.FromCairo(t.AddDays(1));

            if (tabX == "cash")
            {
                var qx = _db.TreasuryTransactions.AsNoTracking().Where(x => x.OccurredAtUtc >= fromX && x.OccurredAtUtc < toX && x.ReversedAtUtc == null);
                if (scopeX is not null) qx = qx.Where(x => x.OfficeId == scopeX);
                var trows = await qx.Select(x => new { x.Direction, x.Amount, x.Category, x.CashBoxId, x.OfficeId }).ToListAsync(ct);
                var boxSvcX = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.CashBoxService>();
                var boxesX = await boxSvcX.ListAsync(scopeX, false, ct);
                var offsX = await _offices.ListAsync(true, ct);
                string OnX(int? id) => id is int oid && offsX.FirstOrDefault(o => o.Id == oid) is { } o ? o.Name : "غير موزّع";
                sb.AppendLine("الخزنة,المكتب,رصيد افتتاحي,وارد الفترة,منصرف الفترة,الرصيد الآن");
                foreach (var b in boxesX)
                {
                    var mine = trows.Where(x => x.CashBoxId == b.Box.Id).ToList();
                    sb.AppendLine($"{Esc(b.Box.Name)},{Esc(OnX(b.Box.OfficeId))},{Money(b.Opening)},{Money(mine.Where(x => x.Direction == LedgerDirection.In).Sum(x => x.Amount))},{Money(mine.Where(x => x.Direction != LedgerDirection.In).Sum(x => x.Amount))},{Money(b.Balance)}");
                }
                sb.AppendLine();
                sb.AppendLine("المكتب,وارد,منصرف,الصافي");
                foreach (var g in trows.GroupBy(x => OnX(x.OfficeId)).OrderByDescending(g => g.Sum(x => x.Amount)))
                {
                    var i2 = g.Where(x => x.Direction == LedgerDirection.In).Sum(x => x.Amount);
                    var o2 = g.Where(x => x.Direction != LedgerDirection.In).Sum(x => x.Amount);
                    sb.AppendLine($"{Esc(g.Key)},{Money(i2)},{Money(o2)},{Money(i2 - o2)}");
                }
                sb.AppendLine();
                sb.AppendLine("البند,وارد,منصرف,الصافي");
                foreach (var g in trows.GroupBy(x => string.IsNullOrWhiteSpace(x.Category) ? "غير مصنّف" : x.Category.Split(" · ")[0]).OrderByDescending(g => g.Sum(x => x.Amount)))
                {
                    var i3 = g.Where(x => x.Direction == LedgerDirection.In).Sum(x => x.Amount);
                    var o3 = g.Where(x => x.Direction != LedgerDirection.In).Sum(x => x.Amount);
                    sb.AppendLine($"{Esc(g.Key)},{Money(i3)},{Money(o3)},{Money(i3 - o3)}");
                }
                return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                    "text/csv; charset=utf-8", $"report-center-cash-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
            }

            if (tabX == "cust")
            {
                var stmtsX = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.FinancialStatementsService>();
                var ag = await stmtsX.ReceivableAgeingAsync(ct);
                sb.AppendLine("الفئة العمرية,المبلغ,عدد التذاكر");
                foreach (var b in ag.Buckets) sb.AppendLine($"{Esc(b.Label)},{Money(b.Amount)},{b.Count}");
                sb.AppendLine($"{Esc("الإجمالي")},{Money(ag.Total)},{ag.Count}");
                return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                    "text/csv; charset=utf-8", $"report-center-customers-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
            }

            if (tabX == "inv")
            {
                var partSvcX = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.PartService>();
                var partsX = await partSvcX.ListAsync(scopeX, ct);
                sb.AppendLine("الصنف,الكود,الكمية,الحد الأدنى,سعر الوحدة,القيمة,الحالة");
                foreach (var pp in partsX)
                    sb.AppendLine($"{Esc(pp.Name)},{Esc(pp.Code)},{pp.Quantity},{pp.MinQuantity},{Money(pp.UnitPrice)},{Money(decimal.Round(pp.UnitPrice * pp.Quantity, 2))},{Esc(pp.Quantity <= pp.MinQuantity ? "عند الحد" : "جيد")}");
                sb.AppendLine($"{Esc("الإجمالي")},,,,{Money(partsX.Sum(x => decimal.Round(x.UnitPrice * x.Quantity, 2)))},,");
                return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                    "text/csv; charset=utf-8", $"report-center-stock-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
            }

            if (tabX == "hr")
            {
                var paySvcX = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.PayrollService>();
                var runsX = await paySvcX.RunsAsync(ct);
                sb.AppendLine("الشهر,الحالة,عدد الموظفين,صافي المرتبات,اعتمده");
                foreach (var r in runsX)
                    sb.AppendLine($"{Esc(r.Period)},{Esc(r.Status == "approved" ? "معتمد" : "مسوّدة")},{r.Items.Count},{Money(r.TotalNet)},{Esc(r.ApprovedBy)}");
                sb.AppendLine($"{Esc("الإجمالي")},,,{Money(runsX.Sum(x => x.TotalNet))},");
                return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                    "text/csv; charset=utf-8", $"report-center-payroll-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
            }

            if (tabX == "stn")
            {
                var pTrips = await _db.Trips.AsNoTracking()
                    .Where(x => x.DepartureAtUtc >= fromX && x.DepartureAtUtc < toX && x.Status != TripStatus.Cancelled)
                    .Select(x => new { x.Id, x.LineName, x.DepartureAtUtc }).ToListAsync(ct);
                var pIds = pTrips.Select(x => x.Id).ToList();
                var pTix = pIds.Count == 0 ? new List<Ticket>()
                    : await _db.Tickets.AsNoTracking().Where(x => pIds.Contains(x.TripId) && x.Status != TicketStatus.Cancelled).ToListAsync(ct);
                var sts = await _db.Stations.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct);
                string Sn(int? id) => id is int sid && sts.FirstOrDefault(x => x.Id == sid) is { } st ? st.Name : "غير محددة";
                sb.AppendLine("محطة الصعود,عدد الركاب,أول وقت صعود,آخر وقت صعود");
                foreach (var g in pTix.GroupBy(x => Sn(x.BoardStationId)).OrderByDescending(g => g.Count()))
                    sb.AppendLine($"{Esc(g.Key)},{g.Count()},{Esc(g.Select(x => x.BoardingTime).Where(x => !string.IsNullOrWhiteSpace(x)).OrderBy(x => x).FirstOrDefault())},{Esc(g.Select(x => x.BoardingTime).Where(x => !string.IsNullOrWhiteSpace(x)).OrderBy(x => x).LastOrDefault())}");
                sb.AppendLine();
                sb.AppendLine("محطة النزول,عدد الركاب");
                foreach (var g in pTix.GroupBy(x => Sn(x.AlightStationId)).OrderByDescending(g => g.Count()))
                    sb.AppendLine($"{Esc(g.Key)},{g.Count()}");
                sb.AppendLine();
                sb.AppendLine("الرحلة,الموعد,تذاكر,أكثر محطة صعود,أكثر محطة نزول");
                foreach (var tr in pTrips.OrderByDescending(x => x.DepartureAtUtc))
                {
                    var mine = pTix.Where(x => x.TripId == tr.Id).ToList();
                    string Top(Func<Ticket, int?> sel)
                    {
                        var g = mine.GroupBy(x => Sn(sel(x))).OrderByDescending(x => x.Count()).FirstOrDefault();
                        return g is null ? "—" : $"{g.Key} ({g.Count()})";
                    }
                    sb.AppendLine($"{Esc(tr.LineName)},{Fmt.DateTime12(tr.DepartureAtUtc)},{mine.Count},{Esc(Top(x => x.BoardStationId))},{Esc(Top(x => x.AlightStationId))}");
                }
                return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                    "text/csv; charset=utf-8", $"report-center-boarding-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
            }

            return BadRequest("التصدير متاح لتبويبات: الخزينة · العملاء · المخزون · المرتبات · الصعود والنزول.");
        }

        var off = await _entity.OfficesAsync(f, t, ct);
        sb.AppendLine("المكتب,المبيعات,المصروفات,صافي الدخل");
        foreach (var row in off.Rows) sb.AppendLine(Csv(row.Name, row.Sales, row.Expenses, row.Net));
        if (off.Unallocated is { } uo) sb.AppendLine(Csv(uo.Name, uo.Sales, uo.Expenses, uo.Net));
        sb.AppendLine(Csv("الإجمالي", off.Rows.Sum(x => x.Sales) + (off.Unallocated?.Sales ?? 0),
            off.Rows.Sum(x => x.Expenses) + (off.Unallocated?.Expenses ?? 0),
            off.Rows.Sum(x => x.Net) + (off.Unallocated?.Net ?? 0)));
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv; charset=utf-8", $"offices-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
    }

    private static string Esc(string? text) => "\"" + (text ?? string.Empty).Replace("\"", "\"\"") + "\"";
    private static string Money(decimal v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private static string Csv(string name, params decimal[] values)
        => string.Join(",", new[] { "\"" + (name ?? string.Empty).Replace("\"", "\"\"") + "\"" }
            .Concat(values.Select(v => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))));
}

/// <summary>سطر ربحية رحلة خارجية كما يعرضه تقرير الرحلات الخارجية.</summary>
public sealed record ExtProfitRow(int TripId, string Code, string LineName, string Origin, string Destination, DateTime DepartureAt,
    string ClientName, string? ClientPhone, string? ContractNo, bool RoundTrip, decimal DistanceKm, decimal TotalCost,
    decimal SuggestedPrice, decimal SalePrice, decimal Profit, decimal Deposit, decimal Remaining, decimal ProfitPerKm,
    decimal PriceVariance, DateTime? ReturnedAt = null, DateTime? DepartedAt = null);
