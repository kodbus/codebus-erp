using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٦٦: المواسم. القواعد: تعارض موسمين على نفس الفترة ← **الأقرب للرحلة** يُطبَّق،
/// ولا تُجمع الزيادات، والموقوف لا يُحسب. بلا مواسم = السعر كما هو حرفيًا.
/// </summary>
public sealed class SeasonService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public SeasonService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Seasons (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, FromDate TEXT NOT NULL, ToDate TEXT NOT NULL,
  Kind TEXT NOT NULL DEFAULT 'increase', Percent TEXT NOT NULL DEFAULT '0', Note TEXT NULL,
  IsActive INTEGER NOT NULL DEFAULT 1, CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public async Task<IReadOnlyList<Season>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        return await _db.Seasons.AsNoTracking().OrderByDescending(s => s.IsActive).ThenBy(s => s.FromDate).ToListAsync(ct);
    }

    public async Task<(bool Ok, string Message)> SaveAsync(int id, string? name, string? fromDate, string? toDate,
        string? kind, decimal percent, string? note, int userId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return (false, "اسم الموسم مطلوب.");
        if (string.IsNullOrWhiteSpace(fromDate) || string.IsNullOrWhiteSpace(toDate)) return (false, "تاريخا البداية والنهاية مطلوبان.");
        if (string.CompareOrdinal(fromDate, toDate) > 0) return (false, "تاريخ البداية بعد النهاية.");
        if (percent <= 0 || percent > 100) return (false, "النسبة بين ٠ و١٠٠.");

        var s = id > 0 ? await _db.Seasons.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        if (id > 0 && s is null) return (false, "الموسم غير موجود.");
        if (s is null)
        {
            s = new Season { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = userId };
            _db.Seasons.Add(s);
        }
        s.Name = n;
        s.FromDate = fromDate!.Trim();
        s.ToDate = toDate!.Trim();
        s.Kind = kind == "discount" ? "discount" : "increase";
        s.Percent = decimal.Round(percent, 2);
        s.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        return (true, id > 0 ? "حُفظ تعديل الموسم." : "أُضيف الموسم.");
    }

    public async Task<bool> ToggleAsync(int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var s = await _db.Seasons.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return false;
        s.IsActive = !s.IsActive;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public sealed record Applied(decimal Price, string? SeasonName, string? Kind, decimal Percent);

    /// <summary>
    /// السعر الفعّال لرحلة بتاريخ انطلاق معيّن. لا مواسم فعّالة تغطي التاريخ ← السعر كما هو.
    /// عند التعارض: يُطبَّق الموسم الأقرب للرحلة (أقل مسافة بين تاريخ الرحلة وفترة الموسم)، ولا يُجمع موسمان.
    /// </summary>
    public async Task<Applied> EffectivePriceAsync(decimal basePrice, DateTime departureUtc, CancellationToken ct = default)
    {
        if (basePrice <= 0m) return new Applied(basePrice, null, null, 0m);
        await EnsureTableAsync(ct);
        var day = Fmt.ToCairo(departureUtc).ToString("yyyy-MM-dd");
        var seasons = await _db.Seasons.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);
        if (seasons.Count == 0) return new Applied(basePrice, null, null, 0m);

        Season? best = null;
        var bestDistance = int.MaxValue;
        foreach (var s in seasons)
        {
            int distance;
            if (string.CompareOrdinal(day, s.FromDate) < 0) distance = Days(s.FromDate, day);
            else if (string.CompareOrdinal(day, s.ToDate) > 0) distance = Days(day, s.ToDate);
            else distance = 0;
            if (distance < bestDistance) { best = s; bestDistance = distance; }
        }
        if (best is null || bestDistance > 0) return new Applied(basePrice, null, null, 0m);

        var delta = decimal.Round(basePrice * best.Percent / 100m, 2);
        var price = best.Kind == "discount" ? basePrice - delta : basePrice + delta;
        if (price < 0m) price = 0m;
        return new Applied(price, best.Name, best.Kind, best.Percent);
    }

    private static int Days(string a, string b)
    {
        if (!DateTime.TryParse(a, out var da) || !DateTime.TryParse(b, out var db)) return int.MaxValue;
        return Math.Abs((int)(db.Date - da.Date).TotalDays);
    }
}
