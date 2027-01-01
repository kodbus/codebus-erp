using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// تقرير الصيانة: لكل حافلة ولكل نوع عطل (أمر المالك ٢٥ ديسمبر).
/// يحسب من تذاكر الصيانة نفسها: عدد التذاكر، المفتوح/قيد العمل/المنجز، تكلفة القطع، أجرة العمل، الإجمالي.
/// حساب فقط — لا يكتب شيئًا ولا يعدّل أي رقم.
/// </summary>
public static class MaintenanceReportService
{
    /// <summary>سطر التقرير: مجمَّع بحافلة أو بنوع عطل أو بورشة.</summary>
    /// <remarks>الكيلومترات والتكلفة لكل ١٠٠ كم تُملأ في تقرير الحافلات فقط (بند ١٢).</remarks>
    public sealed record Row(
        string Name, int Tickets, int Open, int InProgress, int Closed,
        decimal PartsCost, decimal LaborCost, decimal DocsCost, decimal Total)
    {
        /// <summary>الكيلومترات المقطوعة في الفترة (من عدّاد التعبئات) — صفر يعني لا قراءتين.</summary>
        public int Km { get; init; }
        /// <summary>تكلفة الصيانة لكل ١٠٠ كم — NULL عندما لا تتوفر كيلومترات موثوقة.</summary>
        public decimal? Per100 { get; init; }
        /// <summary>متوسط تكلفة التذكرة.</summary>
        public decimal Average => Tickets > 0 ? decimal.Round(Total / Tickets, 2) : 0m;
    }

    /// <summary>
    /// مقارنة الورش لنفس نوع العمل (أمر المالك ٢٨ ديسمبر): أي ورشة أرخص وأيها أسرع في نفس العطل.
    /// متوسط التكلفة ومتوسط أيام الإغلاق لكل (نوع عطل × ورشة)، مع وسم الأرخص والأسرع داخل كل نوع.
    /// </summary>
    public sealed record WorkshopTypeRow(string FaultType, string Workshop, int Tickets, decimal Total,
        decimal Average, double AvgDays, bool Cheapest, bool Fastest);

    /// <summary>سطر التقرير الشهري: شهر واحد بإجماليه.</summary>
    public sealed record MonthRow(string Month, string Label, int Tickets, decimal Total, decimal PartsCost, decimal LaborCost);

    public sealed record Report(
        IReadOnlyList<Row> ByBus,
        IReadOnlyList<Row> ByFaultType,
        int Tickets, int Open, int InProgress, int Closed,
        decimal PartsCost, decimal LaborCost, decimal DocsCost, decimal Total)
    {
        /// <summary>مقارنة الورش (بند ١٣): العدد والإجمالي ومتوسط التذكرة.</summary>
        public IReadOnlyList<Row> ByWorkshop { get; init; } = Array.Empty<Row>();
        /// <summary>مقارنة الورش لنفس نوع العمل — الأرخص والأسرع (أمر المالك ٢٨ ديسمبر).</summary>
        public IReadOnlyList<WorkshopTypeRow> WorkshopByType { get; init; } = Array.Empty<WorkshopTypeRow>();
        /// <summary>آخر ١٢ شهرًا (بند ١٤).</summary>
        public IReadOnlyList<MonthRow> Monthly { get; init; } = Array.Empty<MonthRow>();
        /// <summary>إجمالي الكيلومترات المقطوعة في الفترة لكل الحافلات.</summary>
        public int Km => ByBus.Sum(r => r.Km);
        /// <summary>تكلفة الصيانة لكل ١٠٠ كم لكل الأسطول.</summary>
        public decimal? Per100 => Km > 0 ? decimal.Round(Total / Km * 100m, 2) : null;
    }

    private static Row Group(string name, IEnumerable<MaintenanceTicket> list)
    {
        var t = list.ToList();
        return new Row(
            name, t.Count,
            t.Count(x => x.Status == MaintenanceTicketStatus.Open),
            t.Count(x => x.Status == MaintenanceTicketStatus.InProgress),
            t.Count(x => x.Status == MaintenanceTicketStatus.Closed),
            decimal.Round(t.Sum(x => x.PartsCost), 2),
            decimal.Round(t.Sum(x => x.LaborCost), 2),
            decimal.Round(t.Sum(x => x.DocsCost), 2),
            decimal.Round(t.Sum(x => x.TotalCost), 2));
    }

    /// <summary>
    /// يبني التقرير من قائمة تذاكر (بعد تصفية الفترة في المستدعي) وأسماء الحافلات.
    /// الأسماء غير المعروفة تظهر «حافلة #رقم» بدل أن تختفي من التقرير.
    /// </summary>
    public static Report Build(IEnumerable<MaintenanceTicket> tickets, IReadOnlyDictionary<int, string> busNames,
        IReadOnlyDictionary<int, int>? kmByBus = null, IReadOnlyList<MonthRow>? monthly = null)
    {
        var all = tickets.ToList();
        string BusName(int busId) => busNames.TryGetValue(busId, out var n) && !string.IsNullOrWhiteSpace(n) ? n : "حافلة #" + busId;

        // بند ١٢: تكلفة الصيانة لكل ١٠٠ كم لكل حافلة. الكيلومترات تأتي من عدّاد التعبئات في الفترة.
        var byBus = all
            .GroupBy(t => new { t.BusId, Name = BusName(t.BusId) })
            .Select(g =>
            {
                var row = Group(g.Key.Name, g);
                var km = kmByBus is not null && kmByBus.TryGetValue(g.Key.BusId, out var k) ? k : 0;
                return row with
                {
                    Km = km,
                    Per100 = km > 0 ? decimal.Round(row.Total / km * 100m, 2) : (decimal?)null
                };
            })
            .OrderByDescending(r => r.Total).ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToList();

        // بند ١٣: مقارنة الورش — أي ورشة تكلّف أكثر وأيها ينجز أكثر بتكلفة أقل.
        var byWorkshop = all
            .GroupBy(t => string.IsNullOrWhiteSpace(t.Workshop) ? "غير محددة" : t.Workshop!.Trim())
            .Select(g => Group(g.Key, g))
            .OrderByDescending(r => r.Total).ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToList();

        var byFault = all
            .GroupBy(t => string.IsNullOrWhiteSpace(t.FaultType) ? "غير محدد" : t.FaultType.Trim())
            .Select(g => Group(g.Key, g))
            .OrderByDescending(r => r.Total).ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToList();

        // مقارنة الورش لنفس نوع العمل: متوسط التكلفة ومتوسط أيام الإغلاق، ثم وسم الأرخص والأسرع في كل نوع.
        // «غير محددة» تبقى في الجدول لكنها لا تُقارن ولا تُوسم — لا اسم لها فلا معنى لوسمها.
        // عند التعادل في المتوسط تُوسم كل الورش المتعادلة، لا واحدة عشوائية.
        var pairs = all
            .GroupBy(t => new
            {
                Fault = string.IsNullOrWhiteSpace(t.FaultType) ? "غير محدد" : t.FaultType!.Trim(),
                Shop = string.IsNullOrWhiteSpace(t.Workshop) ? "غير محددة" : t.Workshop!.Trim()
            })
            .Select(g =>
            {
                var closed = g.Where(t => t.ClosedAtUtc is not null).ToList();
                var avgDays = closed.Count == 0 ? 0d : Math.Round(closed.Average(t => (t.ClosedAtUtc!.Value - t.OpenedAtUtc).TotalDays), 1);
                var totalCost = decimal.Round(g.Sum(t => t.TotalCost), 2);
                var costed = closed.Count > 0 ? closed : g.ToList();
                var avgCost = costed.Count > 0 ? decimal.Round(costed.Sum(t => t.TotalCost) / costed.Count, 2) : 0m;
                return new WorkshopTypeRow(g.Key.Fault, g.Key.Shop, g.Count(), totalCost, avgCost, avgDays, false, false);
            })
            .ToList();
        var workshopByType = new List<WorkshopTypeRow>();
        foreach (var grp in pairs.GroupBy(r => r.FaultType).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var named = grp.Where(r => r.Workshop != "غير محددة").ToList();
            var canCompare = named.Count > 1;
            var cheapestCost = named.Count > 0 ? named.Min(r => r.Average) : 0m;
            var timed = named.Where(r => r.AvgDays > 0).ToList();
            var fastestDays = timed.Count > 0 ? timed.Min(r => r.AvgDays) : 0d;
            foreach (var r in grp.OrderBy(r => r.Average).ThenBy(r => r.Workshop, StringComparer.Ordinal))
                workshopByType.Add(r with
                {
                    Cheapest = canCompare && r.Workshop != "غير محددة" && r.Average == cheapestCost,
                    Fastest = canCompare && r.Workshop != "غير محددة" && r.AvgDays > 0 && r.AvgDays == fastestDays
                });
        }

        var total = Group("الإجمالي", all);
        return new Report(byBus, byFault, total.Tickets, total.Open, total.InProgress, total.Closed,
            total.PartsCost, total.LaborCost, total.DocsCost, total.Total)
        {
            ByWorkshop = byWorkshop,
            WorkshopByType = workshopByType,
            Monthly = monthly ?? Array.Empty<MonthRow>()
        };
    }

    /// <summary>
    /// بند ١٤: التقرير الشهري — آخر ١٢ شهرًا، كل شهر بإجماليه، من نفس التذاكر.
    /// الشهور بلا تذاكر تظهر بصفر حتى لا تُقرأ الفجوة كخطأ.
    /// </summary>
    public static IReadOnlyList<MonthRow> Monthly(IEnumerable<MaintenanceTicket> allTickets, DateTime lastMonthStart, int months = 12,
        Func<DateTime, DateTime>? toLocal = null)
    {
        var list = allTickets.ToList();
        toLocal ??= d => d;
        var rows = new List<MonthRow>();
        for (var i = months - 1; i >= 0; i--)
        {
            var start = new DateTime(lastMonthStart.Year, lastMonthStart.Month, 1).AddMonths(-i);
            var end = start.AddMonths(1);
            var slice = list.Where(x => { var loc = toLocal(x.OpenedAtUtc); return loc >= start && loc < end; }).ToList();
            var g = Group("", slice);
            rows.Add(new MonthRow(start.ToString("yyyy-MM"), start.ToString("MM/yyyy"), slice.Count, g.Total, g.PartsCost, g.LaborCost));
        }
        return rows;
    }
}
