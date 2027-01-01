using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// سجل العهد (البند ٢٨): يجمع ما بيد كل موظف من حركات الخزينة نفسها مع طلبات تسوية العهدة
/// (المعتمدة والمعلّقة) في صف واحد لكل موظف — بلا رصيد مخزَّن وبلا معادلة موازية.
/// </summary>
public sealed class CustodyRegisterService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public CustodyRegisterService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public sealed record Row(int UserId, string Name, decimal Holding, decimal Settled, decimal Pending,
        int PendingCount, DateTime? LastSettledAtUtc, string? LastSettledTitle);

    public async Task<IReadOnlyList<Row>> RegisterAsync(Actor actor, CancellationToken ct = default)
    {
        var movements = await _db.TreasuryTransactions.AsNoTracking().ToListAsync(ct);
        var names = await NamesAsync(ct);

        var holders = movements
            .Where(m => EmployeeTreasuryService.HolderOf(m) != 0)
            .Where(m => actor.SeesAllOffices || actor.OfficeId is null || m.OfficeId == actor.OfficeId)
            .GroupBy(EmployeeTreasuryService.HolderOf)
            .Select(g => new
            {
                UserId = g.Key,
                Holding = g.Sum(m => m.Direction == LedgerDirection.In ? m.Amount : -m.Amount)
            })
            .ToDictionary(x => x.UserId, x => x.Holding);

        var requests = await _db.ApprovalRequests.AsNoTracking()
            .Where(r => r.Kind == ApprovalService.Custody)
            .ToListAsync(ct);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid)
            requests = requests.Where(r => r.OfficeId == oid).ToList();

        var byUser = requests.GroupBy(r => r.RequestedByUserId).ToDictionary(g => g.Key, g => g.ToList());
        var ids = holders.Keys.Union(byUser.Keys).ToHashSet();

        var rows = new List<Row>();
        foreach (var id in ids)
        {
            var mine = byUser.TryGetValue(id, out var list) ? list : new List<ApprovalRequest>();
            var settled = mine.Where(r => r.Status == "approved").Sum(r => r.Amount);
            var pending = mine.Where(r => r.Status == "pending").Sum(r => r.Amount);
            var pendingCount = mine.Count(r => r.Status == "pending");
            var last = mine.Where(r => r.Status == "approved" && r.PostedAtUtc != null)
                .OrderByDescending(r => r.PostedAtUtc).FirstOrDefault();
            var holding = holders.TryGetValue(id, out var h) ? h : 0m;
            if (holding == 0m && settled == 0m && pending == 0m) continue;
            rows.Add(new Row(id, names.TryGetValue(id, out var n) ? n : ("#" + id),
                decimal.Round(holding, 2), decimal.Round(settled, 2), decimal.Round(pending, 2), pendingCount,
                last?.PostedAtUtc, last?.Title));
        }
        return rows.OrderByDescending(r => r.Holding).ThenBy(r => r.Name).ToList();
    }

    private async Task<Dictionary<int, string>> NamesAsync(CancellationToken ct)
    {
        var users = await _db.Users.AsNoTracking().Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
        var employees = await _db.Employees.AsNoTracking().Where(e => e.UserId != null)
            .Select(e => new { e.UserId, e.FullName }).ToListAsync(ct);
        var map = new Dictionary<int, string>();
        foreach (var e in employees) map[e.UserId!.Value] = e.FullName;
        foreach (var u in users) if (!map.ContainsKey(u.Id)) map[u.Id] = u.FullName;
        return map;
    }
}
