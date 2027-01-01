using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// «المتصلون الآن»: يُسجَّل من الطلبات الحقيقية (Middleware) لا من تقدير.
/// صف واحد لكل مستخدم يُحدَّث، والجلسة تُعدّ منتهية إذا مرّت مدة الخمول المحددة بلا أي طلب.
/// </summary>
public class PresenceService
{
    public const string IdleMinutesKey = "presence_idle_minutes";
    public const int DefaultIdleMinutes = 15;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;

    public PresenceService(CodeBusDbContext db, IAppClock clock, SettingsService settings)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
    }

    public sealed record Online(int UserId, string FullName, string UserName, string? OfficeName, Role Role,
        string? Device, string? Ip, DateTime LoginAtUtc, DateTime LastSeenUtc)
    {
        public int MinutesAgo => Math.Max(0, (int)Math.Floor((DateTime.UtcNow - LastSeenUtc).TotalMinutes));

        /// <summary>وصف مقروء للجهاز (أمر المالك ٢٦ ديسمبر): هاتف أو كمبيوتر أو لوحي، بدل نص المتصفح الخام.</summary>
        public string DeviceLabel
        {
            get
            {
                var ua = Device ?? "";
                if (ua.Length == 0) return "—";
                if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) || ua.Contains("Tablet", StringComparison.OrdinalIgnoreCase)) return "لوحي";
                if (ua.Contains("Mobile", StringComparison.OrdinalIgnoreCase) || ua.Contains("Android", StringComparison.OrdinalIgnoreCase)
                    || ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)) return "هاتف";
                if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase) || ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase)
                    || ua.Contains("X11", StringComparison.OrdinalIgnoreCase) || ua.Contains("Linux", StringComparison.OrdinalIgnoreCase)) return "كمبيوتر";
                return "جهاز";
            }
        }
    }

    public async Task<int> IdleMinutesAsync(CancellationToken ct = default)
        => int.TryParse(await _settings.GetAsync(IdleMinutesKey, DefaultIdleMinutes.ToString(), ct), out var m)
            ? Math.Clamp(m, 1, 240) : DefaultIdleMinutes;

    public async Task SaveIdleMinutesAsync(int minutes, CancellationToken ct = default)
        => await _settings.SetAsync(IdleMinutesKey, Math.Clamp(minutes, 1, 240).ToString(), ct);

    /// <summary>يسجّل ظهورًا. إن مرّت مدة الخمول تُعدّ جلسة جديدة.</summary>
    public async Task TouchAsync(int userId, string? device, string? ip, int idleMinutes, CancellationToken ct = default)
    {
        if (userId <= 0) return;
        var now = _clock.UtcNow;
        var row = await _db.UserPresences.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (row is null)
        {
            _db.UserPresences.Add(new UserPresence { UserId = userId, LoginAtUtc = now, LastSeenUtc = now, Device = device, Ip = ip });
        }
        else
        {
            if ((now - row.LastSeenUtc).TotalMinutes >= idleMinutes) row.LoginAtUtc = now; // جلسة جديدة
            row.LastSeenUtc = now;
            if (!string.IsNullOrWhiteSpace(device)) row.Device = device;
            if (!string.IsNullOrWhiteSpace(ip)) row.Ip = ip;
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<(IReadOnlyList<Online> People, int ActiveUsers)> ListAsync(CancellationToken ct = default)
    {
        var idle = await IdleMinutesAsync(ct);
        var since = _clock.UtcNow.AddMinutes(-idle);
        var activeUsers = await _db.Users.AsNoTracking().CountAsync(u => u.IsActive, ct);
        var rows = await _db.UserPresences.AsNoTracking().Where(p => p.LastSeenUtc >= since).ToListAsync(ct);
        if (rows.Count == 0) return (Array.Empty<Online>(), activeUsers);

        var ids = rows.Select(r => r.UserId).ToList();
        var users = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName, u.OfficeId, u.Role, u.IsActive }).ToListAsync(ct);
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToListAsync(ct);

        var list = new List<Online>();
        foreach (var r in rows.OrderByDescending(r => r.LastSeenUtc))
        {
            var u = users.FirstOrDefault(x => x.Id == r.UserId);
            if (u is null || !u.IsActive) continue;
            var officeName = u.OfficeId is int oid ? offices.FirstOrDefault(o => o.Id == oid)?.Name : null;
            list.Add(new Online(u.Id, u.FullName, u.UserName, officeName, u.Role, r.Device, r.Ip, r.LoginAtUtc, r.LastSeenUtc));
        }
        return (list, activeUsers);
    }
}
