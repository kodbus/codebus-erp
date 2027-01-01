using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// إشعارات المستخدمين (طلب المالك ٢٤ ديسمبر): سطر واضح لكل طرف في حركة التحويل،
/// يظهر في «مركز الإشعارات» وفي شاشته، ويُعلَّم مقروءًا.
/// </summary>
public sealed class UserNotificationService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public UserNotificationService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public sealed record Row(int Id, DateTime OccurredAtUtc, string Kind, string Title, string Body, bool IsRead);

    public Task EnsureTableAsync(CancellationToken ct = default) => _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS UserNotifications (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  OccurredAtUtc TEXT NOT NULL,
  UserId INTEGER NOT NULL,
  Kind TEXT NOT NULL DEFAULT 'transfer',
  Title TEXT NOT NULL DEFAULT '',
  Body TEXT NOT NULL DEFAULT '',
  RefType TEXT NULL,
  RefId TEXT NULL,
  ReadAtUtc TEXT NULL);", ct);

    public async Task AddAsync(int userId, string kind, string title, string body, string? refType, string? refId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        _db.UserNotifications.Add(new Domain.UserNotification
        {
            OccurredAtUtc = _clock.UtcNow,
            UserId = userId,
            Kind = kind,
            Title = title,
            Body = body,
            RefType = refType,
            RefId = refId
        });
    }

    public async Task<IReadOnlyList<Row>> MineAsync(int userId, int take = 100, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        return await _db.UserNotifications.AsNoTracking()
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.Id).Take(take)
            .Select(n => new Row(n.Id, n.OccurredAtUtc, n.Kind, n.Title, n.Body, n.ReadAtUtc != null))
            .ToListAsync(ct);
    }

    public async Task<int> UnreadCountAsync(int userId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        return await _db.UserNotifications.AsNoTracking().CountAsync(n => n.UserId == userId && n.ReadAtUtc == null, ct);
    }

    public async Task MarkReadAsync(int userId, int? id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var rows = id is int one
            ? await _db.UserNotifications.Where(n => n.Id == one && n.UserId == userId).ToListAsync(ct)
            : await _db.UserNotifications.Where(n => n.UserId == userId && n.ReadAtUtc == null).ToListAsync(ct);
        foreach (var row in rows) row.ReadAtUtc = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
    }
}
