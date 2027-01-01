using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٦٦: المواسم — تعارض ← الأقرب للرحلة، لا جمع، والموقوف لا يُحسب.</summary>
public class SeasonTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-season-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task No_seasons_means_price_is_untouched()
    {
        using var db = Db();
        var svc = new SeasonService(db, new Clock());
        var r = await svc.EffectivePriceAsync(300m, new DateTime(2027, 1, 10, 6, 0, 0, DateTimeKind.Utc));
        Assert.Equal(300m, r.Price);
        Assert.Null(r.SeasonName);
    }

    [Fact]
    public async Task Season_inside_its_window_changes_the_price()
    {
        using var db = Db();
        var svc = new SeasonService(db, new Clock());
        Assert.True((await svc.SaveAsync(0, "عيد", "2027-01-01", "2027-01-15", "increase", 20m, null, 1)).Ok);
        var trip = new DateTime(2027, 1, 10, 6, 0, 0, DateTimeKind.Utc);   // القاهرة = +2 ⇒ 10 يناير
        var up = await svc.EffectivePriceAsync(300m, trip);
        Assert.Equal(360m, up.Price);
        Assert.Equal("عيد", up.SeasonName);

        var outside = await svc.EffectivePriceAsync(300m, new DateTime(2027, 2, 10, 6, 0, 0, DateTimeKind.Utc));
        Assert.Equal(300m, outside.Price);
    }

    [Fact]
    public async Task Overlapping_seasons_apply_one_only_and_never_stack()
    {
        using var db = Db();
        var svc = new SeasonService(db, new Clock());
        await svc.SaveAsync(0, "موسم أ", "2027-01-01", "2027-01-20", "increase", 10m, null, 1);
        await svc.SaveAsync(0, "موسم ب", "2027-01-05", "2027-01-12", "increase", 30m, null, 1);
        // الرحلة داخل الموسمين: يُطبَّق واحد فقط (لا ٣٠+١٠)، والقيمة من أحد الموسمين لا مجموعهما.
        var r = await svc.EffectivePriceAsync(300m, new DateTime(2027, 1, 8, 6, 0, 0, DateTimeKind.Utc));
        Assert.Contains(r.Price, new[] { 330m, 390m });
        Assert.NotEqual(420m, r.Price);
    }

    [Fact]
    public async Task Stopped_season_is_ignored_and_discount_never_goes_negative()
    {
        using var db = Db();
        var svc = new SeasonService(db, new Clock());
        await svc.SaveAsync(0, "خصم كبير", "2027-03-01", "2027-03-31", "discount", 100m, null, 1);
        var s = await db.Seasons.SingleAsync();
        var inWindow = new DateTime(2027, 3, 10, 6, 0, 0, DateTimeKind.Utc);
        Assert.Equal(0m, (await svc.EffectivePriceAsync(300m, inWindow)).Price);   // ١٠٠٪ خصم = صفر لا سالب

        await svc.ToggleAsync(s.Id);
        Assert.Equal(300m, (await svc.EffectivePriceAsync(300m, inWindow)).Price);  // الموقوف لا يُحسب
    }
}
