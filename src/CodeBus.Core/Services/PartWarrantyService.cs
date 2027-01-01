using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// ضمان قطع الغيار (أمر المالك ٢٥ ديسمبر): لكل قطعة مدة ضمان بالأشهر؛ وعند صرفها على تذكرة صيانة
/// يُسجَّل تاريخ انتهاء ضمانها. والتقرير يجيب سؤالين: ما زال تحت الضمان؟ وهل تكرر العطل
/// (نفس القطعة على نفس المركبة) قبل انتهاء ضمان الصرف الأول؟
/// لا تُخترع بيانات: القطعة التي مدة ضمانها صفر لا تظهر في «تحت الضمان» ولا في التكرار.
/// </summary>
public sealed class PartWarrantyService
{
    public sealed record UnderWarranty(string BusNumber, string PartName, int Quantity, DateTime FromUtc,
        DateTime UntilUtc, string TicketNumber, string? TechnicianName, int DaysLeft);

    public sealed record Repeat(string BusNumber, string PartName, DateTime FirstUtc, DateTime RepeatUtc,
        DateTime UntilUtc, string FirstTicket, string RepeatTicket, string? FaultType, decimal Spent = 0m);

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public PartWarrantyService(CodeBusDbContext db, IAppClock clock) { _db = db; _clock = clock; }

    public async Task<IReadOnlyList<UnderWarranty>> UnderWarrantyAsync(int? officeId = null, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var lines = await (from p in _db.MaintenanceTicketParts.AsNoTracking()
                           join t in _db.MaintenanceTickets.AsNoTracking() on p.TicketId equals t.Id
                           where p.WarrantyUntilUtc != null && p.WarrantyUntilUtc > now
                           select new { p.PartName, p.Quantity, p.AtUtc, Until = p.WarrantyUntilUtc!.Value, t.Number, t.TechnicianName, t.BusId, t.OfficeId })
                          .ToListAsync(ct);
        if (officeId is int oid) lines = lines.Where(l => l.OfficeId == oid).ToList();
        if (lines.Count == 0) return Array.Empty<UnderWarranty>();

        var busIds = lines.Select(l => l.BusId).Distinct().ToList();
        var buses = await _db.Buses.AsNoTracking().Where(b => busIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Number }).ToListAsync(ct);
        var names = buses.ToDictionary(b => b.Id, b => b.Number);

        return lines
            .Select(l => new UnderWarranty(names.TryGetValue(l.BusId, out var n) ? n : l.BusId.ToString(),
                l.PartName, l.Quantity, l.AtUtc, l.Until, l.Number, l.TechnicianName,
                Math.Max(0, (int)Math.Ceiling((l.Until - now).TotalDays))))
            .OrderBy(r => r.UntilUtc)
            .ToList();
    }

    public async Task<IReadOnlyList<Repeat>> RepeatsAsync(int? officeId = null, CancellationToken ct = default)
    {
        var lines = await (from p in _db.MaintenanceTicketParts.AsNoTracking()
                           join t in _db.MaintenanceTickets.AsNoTracking() on p.TicketId equals t.Id
                           where p.WarrantyUntilUtc != null
                           select new { p.Id, p.PartId, p.PartName, p.AtUtc, p.Quantity, p.UnitPrice, Until = p.WarrantyUntilUtc!.Value,
                                        t.Number, t.BusId, t.OfficeId, t.FaultType })
                          .OrderBy(x => x.AtUtc).ToListAsync(ct);
        if (officeId is int oid) lines = lines.Where(l => l.OfficeId == oid).ToList();

        var busIds = lines.Select(l => l.BusId).Distinct().ToList();
        var buses = busIds.Count == 0
            ? new List<(int Id, string Number)>()
            : await _db.Buses.AsNoTracking().Where(b => busIds.Contains(b.Id))
                .Select(b => new { b.Id, b.Number }).ToListAsync(ct).ContinueWith(t => t.Result.Select(b => (b.Id, b.Number)).ToList());
        var names = buses.ToDictionary(b => b.Id, b => b.Number);

        var result = new List<Repeat>();
        foreach (var g in lines.GroupBy(l => (l.BusId, l.PartId)))
        {
            var first = g.First();
            var again = g.Skip(1).FirstOrDefault(x => x.AtUtc <= first.Until);
            if (again is null) continue;
            result.Add(new Repeat(names.TryGetValue(g.Key.BusId, out var n) ? n : g.Key.BusId.ToString(),
                first.PartName, first.AtUtc, again.AtUtc, first.Until, first.Number, again.Number, again.FaultType,
                decimal.Round(g.Sum(x => x.UnitPrice * x.Quantity), 2)));
        }
        return result.OrderByDescending(r => r.RepeatUtc).ToList();
    }
}
