using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// قفل اليوم بعد التقفيل (الفكرة ٤، أمر المالك ٢٧ ديسمبر): اليوم المقفول لا تُعدَّل مستنداته
/// إلا بفتح مسجَّل باسم المالك — بمن ومتى ولماذا. الفتح للمالك وحده ويحتاج سببًا مكتوبًا.
/// </summary>
public sealed class DayLockService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public DayLockService(CodeBusDbContext db, IAppClock clock) { _db = db; _clock = clock; }

    public static string Key(DateTime utc) => Fmt.ToCairo(utc).ToString("yyyy-MM-dd");

    public Task<DayLock?> ActiveAsync(DateTime utc, CancellationToken ct = default)
    {
        var key = Key(utc);
        return _db.DayLocks.AsNoTracking()
            .Where(d => d.Day == key && d.UnlockedAtUtc == null)
            .OrderByDescending(d => d.Id).FirstOrDefaultAsync(ct);
    }

    public async Task<bool> IsLockedAsync(DateTime utc, CancellationToken ct = default)
        => await ActiveAsync(utc, ct) is not null;

    public async Task<OperationResult<DayLock>> LockAsync(Actor actor, DateTime cairoDay, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<DayLock>.Fail("قفل اليوم للمالك وحده.", "forbidden");
        var key = cairoDay.ToString("yyyy-MM-dd");
        if (await _db.DayLocks.AnyAsync(d => d.Day == key && d.UnlockedAtUtc == null, ct))
            return OperationResult<DayLock>.Fail("هذا اليوم مقفول بالفعل.", "already_locked");

        var row = new DayLock
        {
            Day = key,
            LockedAtUtc = _clock.UtcNow,
            LockedByUserId = actor.UserId,
            LockedByName = actor.UserName
        };
        _db.DayLocks.Add(row);
        await _db.SaveChangesAsync(ct);
        return OperationResult<DayLock>.Ok(row);
    }

    public async Task<OperationResult> UnlockAsync(Actor actor, string day, string? reason, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult.Fail("فتح يوم مقفول للمالك وحده.", "forbidden");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5)
            return OperationResult.Fail("سبب الفتح مكتوب ومطلوب (٥ أحرف على الأقل).", "reason_required");
        var row = await _db.DayLocks.FirstOrDefaultAsync(d => d.Day == day && d.UnlockedAtUtc == null, ct);
        if (row is null) return OperationResult.Fail("هذا اليوم غير مقفول.", "not_locked");
        row.UnlockedAtUtc = _clock.UtcNow;
        row.UnlockedByUserId = actor.UserId;
        row.UnlockedByName = actor.UserName;
        row.UnlockReason = reason.Trim();
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public Task<List<DayLock>> RecentAsync(int take = 60, CancellationToken ct = default) =>
        _db.DayLocks.AsNoTracking().OrderByDescending(d => d.Day).ThenByDescending(d => d.Id).Take(take).ToListAsync(ct);
}
