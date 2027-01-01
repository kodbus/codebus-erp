using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تقارير الكيانات (أمر المالك ٢٤ ديسمبر):
/// ١) لكل مكتب: المبيعات والمصروفات وصافي الدخل. ٢) لكل حافلة: الإيراد وتفصيل المصروفات وصافي الربح.
/// القاعدة: لا توزيع تقديري لأي مبلغ — ما ليس مربوطًا بمكتب أو بحافلة يظهر في سطر «غير موزّع».
/// </summary>
public sealed class EntityReportService
{
    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;

    public EntityReportService(CodeBusDbContext db, SettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    public sealed record OfficeRow(string Name, decimal Sales, decimal Expenses, decimal Net);

    public sealed record BusRow(string Name, decimal Revenue, decimal Fuel, decimal DriverPay,
        decimal SupervisorPay, decimal Maintenance, decimal TripExpenses, decimal Net, decimal ShipmentRevenue = 0m)
    {
        public decimal Expenses => Fuel + DriverPay + SupervisorPay + Maintenance + TripExpenses;

        /// <summary>إجمالي دخل الحافلة = إيراد التذاكر + إيراد الشحن (أمر المالك ٣٠ ديسمبر).</summary>
        public decimal TotalRevenue => decimal.Round(Revenue + ShipmentRevenue, 2);
    }

    public sealed record Report<T>(IReadOnlyList<T> Rows, T? Unallocated, string FromDate, string ToDate, string Title);

    /// <summary>سطر تقرير السائق: رحلاته في المدة، المقاعد، المباع، الإشغال، الإيراد، وأجره.</summary>

    /// <summary>سطر تقرير المشتريات لكل مورد: فواتير المدة ومدفوعاتها، والرصيد المستحق على كل الفترات.</summary>

    /// <summary>سطر مصروفات: التصنيف ومبلغه وعدد حركاته ونسبته من الإجمالي.</summary>
    public sealed record ExpenseCategoryRow(string Category, decimal Amount, int Count, int SharePercent);

    /// <summary>سطر مصروفات مكتب: المكتب وإجمالي مصروفاته وأكبر تصنيف فيه.</summary>
    public sealed record OfficeExpenseRow(string Office, decimal Amount, string TopCategory, decimal TopAmount);
    public sealed record SupplierPurchaseRow(string Name, int Invoices, decimal Invoiced, decimal PaidInPeriod,
        decimal Balance);

    /// <summary>سطر تقرير الاشتراكات: المبيع والاستخدام والحالة في المدة.</summary>
    public sealed record SubscriptionRow(string Office, int Sold, decimal Revenue, int Active, int ExpiringSoon,
        int Expired, int Exhausted, int Cancelled, decimal Refunded, int TripsTotal, int TripsUsed);

    /// <summary>سطر إشغال رحلة: المقاعد، المباع، المحجوز مؤقتًا، الفارغ، الإيراد، ونسبة الإشغال.</summary>
    public sealed record TripOccupancyRow(int TripId, string When, string Line, string Bus, string Driver,
        int Seats, int Sold, int Held, int Empty, decimal Revenue, int Occupancy);
    public sealed record DriverRow(string Name, string Phone, int Trips, int Seats, int Sold, int Occupancy,
        decimal Revenue, decimal Pay);

    /// <summary>بداية السنة المالية من إعداد المحاسبة (١ = يناير افتراضيًا).</summary>
    public async Task<int> FiscalStartMonthAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(SettingsService.FiscalStartMonth, "1", ct);
        return int.TryParse(raw, out var m) && m >= 1 && m <= 12 ? m : 1;
    }

    /// <summary>يحوّل سنة مالية إلى مدى تواريخ (بداية الشهر الأول حتى نهاية الشهر الأخير).</summary>
    public static (DateTime From, DateTime To) FiscalYearRange(int year, int startMonth)
    {
        var from = new DateTime(year, startMonth, 1);
        var to = from.AddYears(1).AddDays(-1);
        return (from, to);
    }

    public async Task<Report<OfficeRow>> OfficesAsync(DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        Fmt.TryParseCairo(fromCairo.ToString("yyyy-MM-dd"), "00:00", out var fromUtc);
        Fmt.TryParseCairo(toCairo.AddDays(1).ToString("yyyy-MM-dd"), "00:00", out var toUtc);

        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        var sales = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc)
            .Select(t => new { t.OfficeId, t.Price, t.Discount, t.BagAmount })
            .ToListAsync(ct);
        var expenses = await _db.Expenses.AsNoTracking()
            .Where(e => e.ReversedAtUtc == null && e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc)
            .Select(e => new { e.OfficeId, e.Amount })
            .ToListAsync(ct);

        var rows = new List<OfficeRow>();
        foreach (var o in offices)
        {
            var s = sales.Where(x => x.OfficeId == o.Id).Sum(x => x.Price - x.Discount + x.BagAmount);
            var e = expenses.Where(x => x.OfficeId == o.Id).Sum(x => x.Amount);
            rows.Add(new OfficeRow(o.Name, decimal.Round(s, 2), decimal.Round(e, 2), decimal.Round(s - e, 2)));
        }

        // غير موزّع: مبيعات أو مصروفات على مكتب غير موجود في قائمة المكاتب.
        var known = offices.Select(o => o.Id).ToHashSet();
        var unSales = sales.Where(x => !known.Contains(x.OfficeId)).Sum(x => x.Price - x.Discount + x.BagAmount);
        var unExp = expenses.Where(x => !known.Contains(x.OfficeId)).Sum(x => x.Amount);
        var unallocated = unSales != 0 || unExp != 0
            ? new OfficeRow("غير موزّع", decimal.Round(unSales, 2), decimal.Round(unExp, 2), decimal.Round(unSales - unExp, 2))
            : null;

        return new Report<OfficeRow>(rows, unallocated, fromCairo.ToString("yyyy-MM-dd"), toCairo.ToString("yyyy-MM-dd"), "تقرير المكاتب");
    }

    /// <summary>
    /// تقرير أداء السائقين: لكل سائق رحلاته في المدة، ومقاعدها، والتذاكر المباعة، ونسبة الإشغال، والإيراد، وأجره.
    /// الإيراد من التذاكر السارية على رحلاته، والأجر من أجر السائق المسجَّل على الرحلة. لا توزيع تقديري.
    /// </summary>
    /// <summary>
    /// إشغال كل رحلة في المدة: المقاعد، التذاكر السارية، المحجوز مؤقتًا (الحجوزات المؤقتة السارية)،
    /// الفارغ، الإيراد، ونسبة الإشغال. الأرقام من مصادرها: التذاكر من Tickets، والحجز المؤقت من TicketHolds.
    /// </summary>
    public async Task<IReadOnlyList<TripOccupancyRow>> OccupancyAsync(DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        Fmt.TryParseCairo(fromCairo.ToString("yyyy-MM-dd"), "00:00", out var fromUtc);
        Fmt.TryParseCairo(toCairo.AddDays(1).ToString("yyyy-MM-dd"), "00:00", out var toUtc);

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc)
            .OrderBy(t => t.DepartureAtUtc)
            .Select(t => new { t.Id, t.DepartureAtUtc, t.LineName, t.BusNumber, t.SeatCapacity, t.DriverId })
            .ToListAsync(ct);
        if (trips.Count == 0) return Array.Empty<TripOccupancyRow>();

        var ids = trips.Select(t => t.Id).ToList();
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => ids.Contains(t.TripId) && t.Status == TicketStatus.Issued)
            .Select(t => new { t.TripId, t.Price, t.Discount, t.BagAmount })
            .ToListAsync(ct);

        // الحجوزات المؤقتة السارية: جدولها خام (TicketHolds) — قراءة واحدة لكل الرحلات.
        var holds = new Dictionary<int, int>();
        try
        {
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT TripId, COUNT(*) FROM TicketHolds WHERE Released = 0 AND ExpiresAtUtc > @now GROUP BY TripId";
            var prm = cmd.CreateParameter();
            prm.ParameterName = "@now";
            prm.Value = _clockNow();
            cmd.Parameters.Add(prm);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) holds[rd.GetInt32(0)] = rd.GetInt32(1);
        }
        catch
        {
            // لا جدول حجوزات بعد: تُحسب بلا حجز مؤقت.
        }

        var drivers = await _db.Drivers.AsNoTracking().Select(d => new { d.Id, d.FullName }).ToListAsync(ct);
        var rows = new List<TripOccupancyRow>();
        foreach (var t in trips)
        {
            var mine = tickets.Where(x => x.TripId == t.Id).ToList();
            var sold = mine.Count;
            var held = holds.TryGetValue(t.Id, out var h) ? h : 0;
            var seats = t.SeatCapacity;
            var revenue = mine.Sum(x => x.Price - x.Discount + x.BagAmount);
            rows.Add(new TripOccupancyRow(t.Id, Fmt.ToCairo(t.DepartureAtUtc).ToString("yyyy-MM-dd HH:mm"),
                t.LineName, t.BusNumber, drivers.FirstOrDefault(d => d.Id == t.DriverId)?.FullName ?? "—",
                seats, sold, held, Math.Max(0, seats - sold - held), decimal.Round(revenue, 2),
                seats > 0 ? (int)Math.Round(sold * 100.0 / seats) : 0));
        }
        return rows;
    }

    private DateTime _clockNow() => DateTime.UtcNow;

    /// <summary>
    /// تقرير المشتريات والموردين: لكل مورد فواتير المدة (المرحَّلة وغير الملغاة)، والمدفوعات في المدة،
    /// والرصيد المستحق عليه = مجموع فواتيره المرحَّلة − مجموع مدفوعاته (كل الفترات، لا المدة وحدها).
    /// </summary>
    /// <summary>
    /// المصروفات حسب التصنيف: حركات الخزينة الخارجة فقط (بلا الملغاة/المعكوسة) في المدة،
    /// مجمَّعة بالتصنيف مع نسبتها من إجمالي المصروفات، ثم مجمَّعة بالمكتب مع أكبر تصنيف في كل مكتب.
    /// </summary>
    public async Task<(IReadOnlyList<ExpenseCategoryRow> Categories, IReadOnlyList<OfficeExpenseRow> Offices, decimal Total)>
        ExpensesByCategoryAsync(DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        Fmt.TryParseCairo(fromCairo.ToString("yyyy-MM-dd"), "00:00", out var fromUtc);
        Fmt.TryParseCairo(toCairo.AddDays(1).ToString("yyyy-MM-dd"), "00:00", out var toUtc);

        var rows = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.Direction == LedgerDirection.Out && t.ReversedAtUtc == null
                && t.OccurredAtUtc >= fromUtc && t.OccurredAtUtc < toUtc)
            .Select(t => new { t.Category, t.Amount, t.OfficeId })
            .ToListAsync(ct);
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToListAsync(ct);
        var total = decimal.Round(rows.Sum(r => r.Amount), 2);

        var categories = rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Category) ? "غير مصنَّف" : r.Category!.Split(" · ")[0])
            .Select(g => new ExpenseCategoryRow(g.Key, decimal.Round(g.Sum(x => x.Amount), 2), g.Count(),
                total > 0 ? (int)Math.Round(g.Sum(x => x.Amount) * 100m / total) : 0))
            .OrderByDescending(x => x.Amount).ToList();

        var officeRows = rows
            .GroupBy(r => r.OfficeId)
            .Select(g =>
            {
                var name = offices.FirstOrDefault(o => o.Id == g.Key)?.Name ?? "بلا مكتب";
                var top = g.GroupBy(x => string.IsNullOrWhiteSpace(x.Category) ? "غير مصنَّف" : x.Category!.Split(" · ")[0])
                    .OrderByDescending(x => x.Sum(y => y.Amount)).First();
                return new OfficeExpenseRow(name, decimal.Round(g.Sum(x => x.Amount), 2), top.Key, decimal.Round(top.Sum(y => y.Amount), 2));
            })
            .OrderByDescending(x => x.Amount).ToList();

        return (categories, officeRows, total);
    }

    public async Task<IReadOnlyList<SupplierPurchaseRow>> PurchasesAsync(DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        var fs = fromCairo.ToString("yyyy-MM-dd");
        var ts = toCairo.ToString("yyyy-MM-dd");
        var suppliers = await _db.Suppliers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
        var invoices = await _db.PurchaseInvoices.AsNoTracking().Where(i => !i.Cancelled && i.Posted).ToListAsync(ct);
        var payments = await _db.SupplierPayments.AsNoTracking().ToListAsync(ct);

        var rows = new List<SupplierPurchaseRow>();
        foreach (var s in suppliers)
        {
            var mine = invoices.Where(i => i.SupplierId == s.Id).ToList();
            var inPeriod = mine.Where(i => string.CompareOrdinal(i.Date, fs) >= 0 && string.CompareOrdinal(i.Date, ts) <= 0).ToList();
            var paidAll = payments.Where(p => p.SupplierId == s.Id).Sum(p => p.Amount);
            var paidPeriod = payments.Where(p => p.SupplierId == s.Id
                && string.CompareOrdinal(p.Date, fs) >= 0 && string.CompareOrdinal(p.Date, ts) <= 0).Sum(p => p.Amount);
            rows.Add(new SupplierPurchaseRow(s.Name, inPeriod.Count, decimal.Round(inPeriod.Sum(i => i.Total), 2),
                decimal.Round(paidPeriod, 2), decimal.Round(mine.Sum(i => i.Total) - paidAll, 2)));
        }
        return rows;
    }

    /// <summary>
    /// تقرير الاشتراكات: لكل مكتب المبيع في المدة وإيراده، وحالة الاشتراكات الآن (نشط · ينتهي خلال ٧ أيام ·
    /// منتهٍ · مستنفد · ملغى) والمرتجعات، واستخدام الرحلات.
    /// </summary>
    public async Task<IReadOnlyList<SubscriptionRow>> SubscriptionsAsync(DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        var subs = await _db.Subscriptions.AsNoTracking().ToListAsync(ct);
        var fromUtc = Fmt.FromCairo(fromCairo.Date);
        var toUtc = Fmt.FromCairo(toCairo.Date.AddDays(1));
        var today = Fmt.ToCairo(DateTime.UtcNow).Date;

        var rows = new List<SubscriptionRow>();
        foreach (var o in offices)
        {
            var mine = subs.Where(s => s.OfficeId == o.Id).ToList();
            if (mine.Count == 0) continue;
            var sold = mine.Where(s => s.CreatedAtUtc >= fromUtc && s.CreatedAtUtc < toUtc).ToList();
            var live = mine.Where(s => s.Status == "active").ToList();
            rows.Add(new SubscriptionRow(o.Name, sold.Count, decimal.Round(sold.Sum(s => s.Price), 2),
                live.Count(s => s.EndDate.Date >= today),
                live.Count(s => s.EndDate.Date >= today && s.EndDate.Date <= today.AddDays(7)),
                mine.Count(s => s.Status == "active" && s.EndDate.Date < today),
                live.Count(s => s.TripsLeft == 0),
                mine.Count(s => s.Status is "cancelled" or "refunded"),
                decimal.Round(mine.Sum(s => s.RefundAmount), 2),
                mine.Sum(s => s.Trips), mine.Sum(s => s.Used)));
        }
        return rows;
    }

    public async Task<Report<DriverRow>> DriversAsync(DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        Fmt.TryParseCairo(fromCairo.ToString("yyyy-MM-dd"), "00:00", out var fromUtc);
        Fmt.TryParseCairo(toCairo.AddDays(1).ToString("yyyy-MM-dd"), "00:00", out var toUtc);

        var drivers = await _db.Drivers.AsNoTracking().OrderBy(d => d.FullName).ToListAsync(ct);
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc)
            .Select(t => new { t.Id, t.DriverId, t.SeatCapacity, t.DriverPay })
            .ToListAsync(ct);
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc)
            .Select(t => new { t.TripId, t.Price, t.Discount, t.BagAmount })
            .ToListAsync(ct);

        var rows = new List<DriverRow>();
        foreach (var d in drivers)
        {
            var mine = trips.Where(t => t.DriverId == d.Id).ToList();
            var ids = mine.Select(t => t.Id).ToHashSet();
            var sold = tickets.Count(t => ids.Contains(t.TripId));
            var revenue = tickets.Where(t => ids.Contains(t.TripId)).Sum(t => t.Price - t.Discount + t.BagAmount);
            var seats = mine.Sum(t => t.SeatCapacity);
            rows.Add(new DriverRow(d.FullName, d.Phone, mine.Count, seats, sold,
                seats > 0 ? (int)Math.Round(sold * 100.0 / seats) : 0,
                decimal.Round(revenue, 2), decimal.Round(mine.Sum(t => t.DriverPay), 2)));
        }

        // رحلات بلا سائق مسجَّل: تظهر في سطر مستقل حتى لا يضيع إيرادها.
        var orphan = trips.Where(t => t.DriverId == null).ToList();
        DriverRow? unallocated = null;
        if (orphan.Count > 0)
        {
            var ids = orphan.Select(t => t.Id).ToHashSet();
            var sold = tickets.Count(t => ids.Contains(t.TripId));
            var revenue = tickets.Where(t => ids.Contains(t.TripId)).Sum(t => t.Price - t.Discount + t.BagAmount);
            var seats = orphan.Sum(t => t.SeatCapacity);
            unallocated = new DriverRow("بلا سائق مسجَّل", "—", orphan.Count, seats, sold,
                seats > 0 ? (int)Math.Round(sold * 100.0 / seats) : 0,
                decimal.Round(revenue, 2), decimal.Round(orphan.Sum(t => t.DriverPay), 2));
        }

        return new Report<DriverRow>(rows, unallocated, fromCairo.ToString("yyyy-MM-dd"),
            toCairo.ToString("yyyy-MM-dd"), "أداء السائقين");
    }

    public async Task<Report<BusRow>> BusesAsync(DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        Fmt.TryParseCairo(fromCairo.ToString("yyyy-MM-dd"), "00:00", out var fromUtc);
        Fmt.TryParseCairo(toCairo.AddDays(1).ToString("yyyy-MM-dd"), "00:00", out var toUtc);

        var buses = await _db.Buses.AsNoTracking().OrderBy(b => b.Number).ToListAsync(ct);
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc)
            .Select(t => new { t.Id, t.BusNumber, t.DriverPay, t.SupervisorPay })
            .ToListAsync(ct);
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc)
            .Select(t => new { t.TripId, t.Price, t.Discount, t.BagAmount })
            .ToListAsync(ct);
        var fuel = await _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null)
            .Where(f => f.Date >= fromCairo && f.Date < toCairo.AddDays(1))
            .Select(f => new { f.BusId, f.Cost }).ToListAsync(ct);
        var maintenance = await _db.BusMaintenances.AsNoTracking().Where(m => m.VoidedAtUtc == null)
            .Where(m => m.Date >= fromCairo && m.Date < toCairo.AddDays(1))
            .Select(m => new { m.BusId, m.Cost }).ToListAsync(ct);
        var tripExpenses = await _db.Expenses.AsNoTracking()
            .Where(e => e.ReversedAtUtc == null && e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc)
            .Select(e => new { e.BusId, e.TripId, e.Amount }).ToListAsync(ct);
        // إيراد الشحن في المدة (أمر المالك ٣٠ ديسمبر): يُنسب إلى حافلة رحلة الشحنة،
        // وشحنة بلا رحلة أو على رحلة بلا حافلة معروفة تبقى في «غير موزّع».
        var shipments = await _db.Shipments.AsNoTracking()
            .Where(sh => sh.VoidedAtUtc == null && sh.TripId != null && sh.AtUtc >= fromUtc && sh.AtUtc < toUtc)
            .Select(sh => new { TripId = sh.TripId!.Value, sh.Fare, sh.Amount }).ToListAsync(ct);

        var byTrip = trips.ToDictionary(t => t.Id);
        var rows = new List<BusRow>();
        var matchedTripIds = new HashSet<int>();
        var matchedExpenseKeys = new HashSet<(int?, int?)>();

        foreach (var bus in buses)
        {
            var busTrips = trips.Where(t => (t.BusNumber ?? string.Empty).Trim() == (bus.Number ?? string.Empty).Trim()).ToList();
            foreach (var t in busTrips) matchedTripIds.Add(t.Id);
            var tripIds = busTrips.Select(t => t.Id).ToHashSet();

            var revenue = tickets.Where(t => tripIds.Contains(t.TripId)).Sum(t => t.Price - t.Discount + t.BagAmount);
            var driverPay = busTrips.Sum(t => t.DriverPay);
            var supervisorPay = busTrips.Sum(t => t.SupervisorPay);
            var fuelCost = fuel.Where(f => f.BusId == bus.Id).Sum(f => f.Cost);
            var maintCost = maintenance.Where(m => m.BusId == bus.Id).Sum(m => m.Cost);
            var expensesOfBus = tripExpenses.Where(e => e.BusId == bus.Id || (e.TripId != null && tripIds.Contains(e.TripId.Value))).ToList();
            foreach (var e in expensesOfBus) matchedExpenseKeys.Add((e.BusId, e.TripId));
            var tripExp = expensesOfBus.Sum(e => e.Amount);

            var shipmentRevenue = decimal.Round(shipments.Where(sh => tripIds.Contains(sh.TripId))
                .Sum(sh => sh.Fare ?? sh.Amount), 2);
            var row = new BusRow(bus.Number, decimal.Round(revenue, 2), decimal.Round(fuelCost, 2),
                decimal.Round(driverPay, 2), decimal.Round(supervisorPay, 2), decimal.Round(maintCost, 2),
                decimal.Round(tripExp, 2), 0m, shipmentRevenue);
            rows.Add(row with { Net = decimal.Round(row.TotalRevenue - row.Expenses, 2) });
        }

        // غير موزّع: كل ما لم يُربط بحافلة معروفة — لا يُوزَّع على أي حافلة.
        var knownBusNumbers = buses.Select(b => (b.Number ?? string.Empty).Trim()).ToHashSet();
        var orphanTrips = trips.Where(t => !matchedTripIds.Contains(t.Id)).ToList();
        var orphanTripIds = orphanTrips.Select(t => t.Id).ToHashSet();
        var unRevenue = tickets.Where(t => orphanTripIds.Contains(t.TripId)).Sum(t => t.Price - t.Discount + t.BagAmount);
        var unDriver = orphanTrips.Sum(t => t.DriverPay);
        var unSupervisor = orphanTrips.Sum(t => t.SupervisorPay);
        var unTripExp = tripExpenses
            .Where(e => (e.BusId == null && e.TripId == null) ||
                        (e.TripId != null && orphanTripIds.Contains(e.TripId.Value)) ||
                        (e.BusId != null && !buses.Any(b => b.Id == e.BusId)))
            .Sum(e => e.Amount);

        var unShipment = decimal.Round(shipments.Where(sh => !matchedTripIds.Contains(sh.TripId))
            .Sum(sh => sh.Fare ?? sh.Amount), 2);
        BusRow? unallocated = null;
        if (unRevenue != 0 || unDriver != 0 || unSupervisor != 0 || unTripExp != 0 || unShipment != 0)
        {
            var r = new BusRow("غير موزّع", decimal.Round(unRevenue, 2), 0m, decimal.Round(unDriver, 2),
                decimal.Round(unSupervisor, 2), 0m, decimal.Round(unTripExp, 2), 0m, unShipment);
            unallocated = r with { Net = decimal.Round(r.TotalRevenue - r.Expenses, 2) };
        }

        _ = knownBusNumbers;
        return new Report<BusRow>(rows, unallocated, fromCairo.ToString("yyyy-MM-dd"), toCairo.ToString("yyyy-MM-dd"), "تقرير الحافلات");
    }
}
