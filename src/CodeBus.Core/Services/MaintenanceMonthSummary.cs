namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة د (البند ٦): قسم الصيانة في التقرير الشهري للمالك — عدد التذاكر ومفتوحها ومغلقها،
/// الأجرة والقطع والمصاريف وإجماليها، الحافلات التي عملت عليها، وأكثر عطل تكرارًا.
/// </summary>
public static class MaintenanceMonthSummary
{
    public sealed record Row(int Tickets, int Open, int Closed, decimal Labor, decimal Parts, decimal Docs, int Buses, string TopFault)
    {
        public decimal Total => decimal.Round(Labor + Parts + Docs, 2);
    }

    public static Row Build(IEnumerable<Domain.MaintenanceTicket> tickets)
    {
        var list = tickets.ToList();
        if (list.Count == 0) return new Row(0, 0, 0, 0m, 0m, 0m, 0, "—");
        var top = list
            .GroupBy(t => string.IsNullOrWhiteSpace(t.FaultType) ? "عام" : t.FaultType!.Trim())
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key)
            .First();
        return new Row(
            list.Count,
            list.Count(t => t.Status != Domain.MaintenanceTicketStatus.Closed),
            list.Count(t => t.Status == Domain.MaintenanceTicketStatus.Closed),
            decimal.Round(list.Sum(t => t.LaborCost), 2),
            decimal.Round(list.Sum(t => t.PartsCost), 2),
            decimal.Round(list.Sum(t => t.DocsCost), 2),
            list.Select(t => t.BusId).Distinct().Count(),
            $"{top.Key} ({top.Count()})");
    }
}
