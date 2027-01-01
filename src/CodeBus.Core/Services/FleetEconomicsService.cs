using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// اقتصاديات الأسطول (الدفعة أ — أمر المالك ٢٨ ديسمبر): تكلفة التعطل وفوات الإيراد، أيام توقف كل حافلة،
/// قرار الإحلال بالأرقام، الإطارات كأصل (تكلفة الكيلومتر لكل ماركة)، كفاءة الوقود لتر/١٠٠ كم لكل سائق،
/// ومقارنة تكلفة الورش بعرض عقد سنوي.
/// حساب فقط من بيانات البرنامج — ولا رقم يُخترع: ما لا بيانات له يظهر «—» مع سبب واضح.
/// </summary>
public static class FleetEconomicsService
{
    public sealed record BusDowntime(int BusId, string BusNumber, int Tickets, int OpenTickets, double DowntimeDays,
        decimal MaintenanceCost, decimal? RevenuePerDay, decimal? LostRevenue, decimal? CostPer100Km, int Km)
    {
        /// <summary>إيراد الحافلة لكل ١٠٠ كم — يُقارن بتكلفة الصيانة لكل ١٠٠ كم في نفس السطر.</summary>
        public decimal? RevenuePer100Km { get; init; }
        /// <summary>الفارق: إيراد − تكلفة صيانة لكل ١٠٠ كم (موجب = تكلفة الصيانة لا تلتهم الإيراد).</summary>
        public decimal? MarginPer100Km => RevenuePer100Km.HasValue && CostPer100Km.HasValue
            ? decimal.Round(RevenuePer100Km.Value - CostPer100Km.Value, 2) : null;
    }

    public sealed record ReplacementVerdict(int BusId, string BusNumber, string Verdict, string Reason,
        decimal? CostPer100Km, decimal MedianCostPer100Km, int Km);

    public sealed record BrandCost(string Brand, int Tires, int Km, decimal Cost, decimal? CostPerKm);

    public sealed record DriverFuel(string DriverName, decimal Litres, int Km, decimal? Per100, int TripsWithoutKm);

    public sealed record WorkshopRow(string Workshop, int Tickets, decimal Spend12m, decimal? AnnualOffer, decimal? Savings);

    public sealed record Report(
        IReadOnlyList<BusDowntime> Buses,
        IReadOnlyList<ReplacementVerdict> Replacements,
        IReadOnlyList<BrandCost> Brands,
        IReadOnlyList<DriverFuel> Drivers,
        IReadOnlyList<WorkshopRow> Workshops,
        decimal TotalDowntimeDays, decimal TotalLostRevenue, decimal TotalMaintenanceCost);

    /// <summary>أيام التوقف = مجموع (الإغلاق − الفتح) للتذاكر المغلقة، و(الآن − الفتح) للمفتوحة.</summary>
    public static double DowntimeDays(MaintenanceTicket t, DateTime nowUtc)
    {
        var end = t.ClosedAtUtc ?? nowUtc;
        var days = (end - t.OpenedAtUtc).TotalDays;
        return days > 0 ? Math.Round(days, 1) : 0;
    }

    /// <summary>إيراد الحافلة في اليوم = إيراد تذاكرها ÷ عدد أيام التشغيل التي باعت فيها. NULL بلا بيانات.</summary>
    public static decimal? RevenuePerDay(IEnumerable<Ticket> tickets)
    {
        var issued = tickets.Where(t => t.Status == TicketStatus.Issued).ToList();
        if (issued.Count == 0) return null;
        var days = issued.Select(t => t.IssuedAtUtc.Date).Distinct().Count();
        if (days == 0) return null;
        return decimal.Round(issued.Sum(t => t.Price - t.Discount) / days, 2);
    }

    /// <summary>حكم الإحلال: تكلفة الصيانة لكل ١٠٠ كم مقابل وسيط الأسطول + أيام التوقف. لا سعر حافلة مخترع.</summary>
    public static (string Verdict, string Reason) Replacement(decimal? costPer100, decimal median, double downtimeDays)
    {
        if (costPer100 is null) return ("بيانات ناقصة", "لا كيلومترات موثوقة لهذه الحافلة (عدّاد أو GPS).");
        var ratio = median > 0 ? costPer100.Value / median : 1m;
        if (ratio >= 1.5m || downtimeDays >= 20)
            return ("مرشَّحة للإحلال",
                $"تكلفتها لكل ١٠٠ كم {costPer100:0.##} مقابل وسيط الأسطول {median:0.##} (×{ratio:0.0#}) وتوقفها {downtimeDays:0.#} يومًا.");
        if (ratio >= 1.2m || downtimeDays >= 10)
            return ("تحت المراقبة",
                $"تكلفتها لكل ١٠٠ كم {costPer100:0.##} مقابل الوسيط {median:0.##} وتوقفها {downtimeDays:0.#} يومًا.");
        return ("سليمة اقتصاديًا",
            $"تكلفتها لكل ١٠٠ كم {costPer100:0.##} عند الوسيط {median:0.##} وتوقفها {downtimeDays:0.#} يومًا.");
    }

    /// <summary>تكلفة الكيلومتر لكل ماركة إطار: مجموع السعر ÷ مجموع الكيلومترات (التركيب ← الخلع أو العدّاد الحالي).</summary>
    public static IReadOnlyList<BrandCost> TireBrands(IEnumerable<Tire> tires, Func<int, int> currentKmOfBus)
    {
        var rows = tires.Where(t => !string.IsNullOrWhiteSpace(t.Brand))
            .GroupBy(t => t.Brand!.Trim())
            .Select(g =>
            {
                var km = 0;
                var cost = 0m;
                foreach (var t in g)
                {
                    var end = t.RemovedKm ?? currentKmOfBus(t.BusId);
                    var run = end - t.InstalledKm;
                    if (run > 0) km += run;
                    cost += t.PurchasePrice ?? 0m;
                }
                return new BrandCost(g.Key, g.Count(), km, decimal.Round(cost, 2),
                    km > 0 && cost > 0 ? decimal.Round(cost / km, 3) : (decimal?)null);
            })
            .OrderByDescending(x => x.Cost)
            .ToList();
        return rows;
    }

    /// <summary>لتر/١٠٠ كم لكل سائق من تعبئات مربوطة برحلات لها مسافة فعلية — وما لا مسافة له يُعدّ ويُعلَن.</summary>
    public static IReadOnlyList<DriverFuel> FuelByDriver(IEnumerable<FuelLog> fuel, IEnumerable<Trip> trips, IReadOnlyDictionary<int, string> driverNames)
    {
        var tripById = trips.Where(t => t.Id > 0).ToDictionary(t => t.Id);
        var rows = fuel.Where(f => !f.IsVoided && f.TripId is int)
            .GroupBy(f => tripById.TryGetValue(f.TripId!.Value, out var tr) ? tr.DriverId : null)
            .Select(g =>
            {
                var name = g.Key is int did && driverNames.TryGetValue(did, out var n) ? n : "غير مسجَّل";
                var litres = g.Sum(x => x.Litres);
                var km = 0;
                var missing = 0;
                foreach (var f in g)
                {
                    var trip = tripById[f.TripId!.Value];
                    if (trip.GpsActualKm is decimal a && a > 0) km += (int)a;
                    else missing++;
                }
                return new DriverFuel(name, decimal.Round(litres, 2), km,
                    km > 0 ? decimal.Round(litres / km * 100m, 2) : (decimal?)null, missing);
            })
            .OrderByDescending(x => x.Litres)
            .ToList();
        return rows;
    }

    /// <summary>يبني التقرير كاملًا من بيانات الفترة.</summary>
    public static Report Build(
        IReadOnlyList<Bus> buses, IReadOnlyList<MaintenanceTicket> tickets, IReadOnlyList<Ticket> sales,
        IReadOnlyList<Tire> tires, IReadOnlyList<FuelLog> fuel, IReadOnlyList<Trip> trips, IReadOnlyList<Expense> expenses,
        IReadOnlyDictionary<int, string> driverNames, IReadOnlyDictionary<string, decimal> workshopOffers,
        DateTime nowUtc)
    {
        var salesByBus = sales.GroupBy(s => s.Trip?.BusId ?? 0).ToDictionary(g => g.Key, g => g.ToList());
        var kmOfBus = buses.ToDictionary(b => b.Id, b => b.OdometerKm ?? 0);

        var rows = new List<BusDowntime>();
        foreach (var b in buses)
        {
            var mine = tickets.Where(t => t.BusId == b.Id).ToList();
            var days = mine.Sum(t => DowntimeDays(t, nowUtc));
            var cost = mine.Sum(t => t.TotalCost);
            var perDay = salesByBus.TryGetValue(b.Id, out var s) ? RevenuePerDay(s) : null;
            var km = kmOfBus.GetValueOrDefault(b.Id);
            var revenue = s?.Where(t => t.Status == TicketStatus.Issued).Sum(t => t.Price - t.Discount) ?? 0m;
            rows.Add(new BusDowntime(b.Id, b.Number, mine.Count,
                mine.Count(t => t.Status != MaintenanceTicketStatus.Closed), days, decimal.Round(cost, 2),
                perDay, perDay is decimal pd ? decimal.Round(pd * (decimal)days, 2) : null,
                km > 0 ? decimal.Round(cost / km * 100m, 2) : null, km)
            {
                RevenuePer100Km = km > 0 && revenue > 0 ? decimal.Round(revenue / km * 100m, 2) : null
            });
        }
        rows = rows.OrderByDescending(r => r.MaintenanceCost).ToList();

        var withCost = rows.Where(r => r.CostPer100Km.HasValue).Select(r => r.CostPer100Km!.Value).OrderBy(x => x).ToList();
        var median = withCost.Count == 0 ? 0m : withCost[withCost.Count / 2];
        var verdicts = rows.Select(r =>
        {
            var (v, why) = Replacement(r.CostPer100Km, median, r.DowntimeDays);
            return new ReplacementVerdict(r.BusId, r.BusNumber, v, why, r.CostPer100Km, median, r.Km);
        }).OrderByDescending(v => v.Verdict == "مرشَّحة للإحلال").ThenByDescending(v => v.CostPer100Km ?? 0).ToList();

        // الورش تجمع نوعين من الصرف: تذاكر الصيانة، والمصروفات الموسومة بورشة (الدفعة ب: أبعاد المصروف).
        var spendByWorkshop = new Dictionary<string, (int Tickets, decimal Spend)>();
        foreach (var g in tickets.Where(t => !string.IsNullOrWhiteSpace(t.Workshop)).GroupBy(t => t.Workshop!.Trim()))
            spendByWorkshop[g.Key] = (g.Count(), decimal.Round(g.Sum(t => t.TotalCost), 2));
        foreach (var g in expenses.Where(e => e.ReversedAtUtc is null && !string.IsNullOrWhiteSpace(e.Workshop)).GroupBy(e => e.Workshop!.Trim()))
        {
            var cur = spendByWorkshop.TryGetValue(g.Key, out var v) ? v : (0, 0m);
            spendByWorkshop[g.Key] = (cur.Item1, decimal.Round(cur.Item2 + g.Sum(e => e.Amount), 2));
        }
        var workshops = spendByWorkshop
            .Select(kv =>
            {
                var (cnt, spend) = kv.Value;
                var offer = workshopOffers.TryGetValue(kv.Key, out var o) && o > 0 ? o : (decimal?)null;
                return new WorkshopRow(kv.Key, cnt, spend, offer, offer is decimal od ? decimal.Round(spend - od, 2) : null);
            })
            .OrderByDescending(x => x.Spend12m)
            .ToList();

        return new Report(rows, verdicts, TireBrands(tires, id => kmOfBus.GetValueOrDefault(id)),
            FuelByDriver(fuel, trips, driverNames), workshops,
            (decimal)rows.Sum(r => r.DowntimeDays), rows.Sum(r => r.LostRevenue ?? 0), rows.Sum(r => r.MaintenanceCost));
    }
}
