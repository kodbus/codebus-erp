using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// سجل التدقيق. الإضافة هنا لا تُحفظ وحدها: تُحفظ مع العملية نفسها في نفس المعاملة،
/// فلا توجد عملية بلا أثر ولا أثر بلا عملية.
/// </summary>
public class AuditService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public AuditService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public AuditLog Log(Actor? actor, string action, string entityType, string? entityId, string details)
    {
        var entry = new AuditLog
        {
            OccurredAtUtc = _clock.UtcNow,
            UserId = actor?.UserId,
            UserName = actor?.UserName ?? "غير معروف",
            RoleName = actor?.RoleName ?? "غير معروف",
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Details = details,
            Machine = actor?.Machine
        };
        _db.AuditLogs.Add(entry);
        return entry;
    }

    public async Task<IReadOnlyList<AuditLog>> RecentAsync(int take = 200, CancellationToken ct = default)
        => await _db.AuditLogs.OrderByDescending(a => a.Id).Take(take).ToListAsync(ct);

    /// <summary>محاولات الدخول الفاشلة وحدها — تُعرض للمالك في سجل التدقيق.</summary>
    public async Task<IReadOnlyList<AuditLog>> FailedLoginsAsync(int take = 100, CancellationToken ct = default)
        => await _db.AuditLogs.Where(a => a.Action.Contains("فاشلة"))
            .OrderByDescending(a => a.Id).Take(take).ToListAsync(ct);
}
