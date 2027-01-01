using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>طلب المالك ٢٦ ديسمبر: حجم خط الواجهة محفوظ في حساب المستخدم (صغير · عادي · كبير · كبير جدًا).</summary>
public sealed class UiPrefsService
{
    private readonly CodeBusDbContext _db;
    public UiPrefsService(CodeBusDbContext db) => _db = db;

    public static readonly (int Level, string Name, double Scale)[] Levels =
    {
        (0, "صغير", 0.90), (1, "عادي", 1.00), (2, "كبير", 1.12), (3, "كبير جدًا", 1.25)
    };

    public static double ScaleOf(int level) => Levels.FirstOrDefault(l => l.Level == level).Scale is var s && s > 0 ? s : 1.0;
    public static string NameOf(int level) => Levels.FirstOrDefault(l => l.Level == level).Name ?? "عادي";

    public async Task<int> GetLevelAsync(Actor actor, CancellationToken ct = default)
    {
        var v = await _db.Users.AsNoTracking().Where(u => u.Id == actor.UserId).Select(u => u.FontScale).FirstOrDefaultAsync(ct);
        return v is >= 0 and <= 3 ? v.Value : 1;
    }

    public async Task<List<string>> GetNavClosedAsync(Actor actor, CancellationToken ct = default)
    {
        var json = await _db.Users.AsNoTracking().Where(u => u.Id == actor.UserId).Select(u => u.NavClosedJson).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try { return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json!) ?? new List<string>(); }
        catch { return new List<string>(); }
    }

    public async Task<List<string>> SetNavClosedAsync(Actor actor, IEnumerable<string>? closed, CancellationToken ct = default)
    {
        var list = (closed ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(30).ToList();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);
        if (user is null) return list;
        user.NavClosedJson = System.Text.Json.JsonSerializer.Serialize(list);
        await _db.SaveChangesAsync(ct);
        return list;
    }

    public async Task<int> SetLevelAsync(Actor actor, int level, CancellationToken ct = default)
    {
        if (level < 0 || level > 3) level = 1;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);
        if (user is null) return 1;
        user.FontScale = level;
        await _db.SaveChangesAsync(ct);
        return level;
    }
}
