using CodeBus.Core.Data;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class ScaleBarcodeTests
{
    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-scale-" + Guid.NewGuid().ToString("N") + ".db")
            .Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task Disabled_by_default_parses_and_builds_nothing()
    {
        using var db = Db();
        var svc = new ScaleBarcodeService(db, new SettingsService(db));
        var cfg = await svc.ConfigAsync();
        Assert.False(cfg.Enabled);
        Assert.Null(await svc.ParseAsync("2200015012345"));
        Assert.Null(await svc.BuildAsync("15", 1.234m));
    }

    [Fact]
    public async Task Enabled_weight_format_round_trips()
    {
        using var db = Db();
        var svc = new ScaleBarcodeService(db, new SettingsService(db));
        await svc.SaveAsync(true, 12, "22", 5, 5, "weight", false);
        var built = await svc.BuildAsync("15", 1.234m);
        Assert.Equal("220001501234", built);
        var parsed = await svc.ParseAsync(built);
        Assert.NotNull(parsed);
        Assert.Equal("00015", parsed!.Plu);
        Assert.Equal(1.234m, parsed.Value);
        Assert.True(parsed.IsWeight);
    }

    [Fact]
    public async Task Enabled_price_format_uses_piastres()
    {
        using var db = Db();
        var svc = new ScaleBarcodeService(db, new SettingsService(db));
        await svc.SaveAsync(true, 11, "22", 4, 5, "price", false);
        var built = await svc.BuildAsync("7", 12.50m);
        Assert.Equal("22000701250", built);
        var parsed = await svc.ParseAsync(built);
        Assert.Equal(12.50m, parsed!.Value);
        Assert.False(parsed.IsWeight);
    }

    [Fact]
    public async Task Wrong_length_or_prefix_is_rejected()
    {
        using var db = Db();
        var svc = new ScaleBarcodeService(db, new SettingsService(db));
        await svc.SaveAsync(true, 12, "22", 5, 5, "weight", false);
        Assert.Null(await svc.ParseAsync("12345"));
        Assert.Null(await svc.ParseAsync("33000151234"));
        Assert.Null(await svc.ParseAsync(""));
    }
}
