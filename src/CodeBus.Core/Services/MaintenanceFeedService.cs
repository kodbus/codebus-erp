using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// مصدر واحد لبند الصيانة (أمر المالك ٢٨ ديسمبر: «بند الصيانة اللي في الأسطول يكون في شاشة الصيانة»).
/// بندٌ يُسجَّل على الحافلة في صفحة الأسطول يُحفظ في BusMaintenances، وتذكرة الصيانة في MaintenanceTickets.
/// هذه الخدمة تقرأ الاثنين معًا، فلا يظهر «لم يُسجَّل بعد» لحافلة لها صيانة مسجّلة في الأسطول.
/// </summary>
public sealed class MaintenanceFeedService
{
    private readonly CodeBusDbContext _db;

    public MaintenanceFeedService(CodeBusDbContext db) => _db = db;

    /// <summary>آخر تنفيذ لكل نوع صيانة: الأحدث من إغلاق تذكرة أو سجل صيانة في الأسطول.</summary>
    public async Task<IReadOnlyDictionary<string, DateTime>> LastDoneByTypeAsync(IReadOnlyCollection<int> busIds,
        CancellationToken ct = default)
    {
        var map = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        if (busIds.Count == 0) return map;

        var closed = await _db.MaintenanceTickets.AsNoTracking()
            .Where(t => busIds.Contains(t.BusId) && t.Status == MaintenanceTicketStatus.Closed
                        && t.ClosedAtUtc != null && t.MaintType != null)
            .GroupBy(t => t.MaintType!)
            .Select(g => new { Type = g.Key, Last = g.Max(x => x.ClosedAtUtc) })
            .ToListAsync(ct);
        foreach (var c in closed)
            if (c.Last is DateTime d && !string.IsNullOrWhiteSpace(c.Type)) map[c.Type] = d;

        var logs = await _db.BusMaintenances.AsNoTracking()
            .Where(m => busIds.Contains(m.BusId) && m.VoidedAtUtc == null)
            .GroupBy(m => m.Type)
            .Select(g => new { Type = g.Key, Last = g.Max(x => x.Date) })
            .ToListAsync(ct);
        foreach (var l in logs)
            if (!string.IsNullOrWhiteSpace(l.Type) && (!map.TryGetValue(l.Type, out var cur) || l.Last > cur))
                map[l.Type] = l.Last;
        return map;
    }
    /// <summary>أحدث سجلات الصيانة المكتوبة من صفحة الأسطول — تُعرض في شاشة الصيانة نفسها.</summary>
    public async Task<IReadOnlyList<(int BusId, string Type, DateTime Date)>> RecentBusLogsAsync(
        IReadOnlyCollection<int> busIds, int take = 15, CancellationToken ct = default)
    {
        if (busIds.Count == 0) return Array.Empty<(int, string, DateTime)>();
        var rows = await _db.BusMaintenances.AsNoTracking()
            .Where(m => busIds.Contains(m.BusId) && m.VoidedAtUtc == null)
            .OrderByDescending(m => m.Date).ThenByDescending(m => m.Id)
            .Take(take)
            .Select(m => new { m.BusId, m.Type, m.Date })
            .ToListAsync(ct);
        return rows.Select(r => (r.BusId, r.Type, r.Date)).ToList();
    }
}
