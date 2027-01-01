using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class ShipmentTrackingTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-shiptrack-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<Shipment> SeedAsync(CodeBusDbContext db, string code = "SHP-1001", string phone = "01001234567")
    {
        var s = new Shipment
        {
            Code = code, SenderName = "مرسل", SenderPhone = "01100000000",
            ReceiverName = "مستلم", ReceiverPhone = phone, Pieces = 2, Amount = 50m,
            AtUtc = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc)
        };
        db.Shipments.Add(s); await db.SaveChangesAsync();
        return s;
    }

    [Fact]
    public async Task Track_requires_code_and_last_four_digits_together()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new ShipmentTrackingService(db, new Clock(), new AuditService(db, new Clock()));

        Assert.Null(await svc.TrackAsync("SHP-1001", null));
        Assert.Null(await svc.TrackAsync("SHP-1001", "9999"));
        Assert.Null(await svc.TrackAsync("SHP-XXXX", "4567"));

        var ok = await svc.TrackAsync("SHP-1001", "4567");
        Assert.NotNull(ok);
        Assert.Equal("مسجّلة", ok!.Status);
        Assert.Equal("****4567", ok.ReceiverMasked);
    }

    [Fact]
    public async Task Loading_then_delivering_moves_the_status_and_undo_steps_back()
    {
        using var db = Db();
        var s = await SeedAsync(db);
        var svc = new ShipmentTrackingService(db, new Clock(), new AuditService(db, new Clock()));

        var load = await svc.LoadByScanAsync("SHP-1001", "مشرف");
        Assert.True(load.Ok);
        Assert.False((await svc.LoadByScanAsync("SHP-1001", "مشرف")).Ok); // لا تحميل مرتين

        Assert.True((await svc.DeliverAsync(s.Id, "مشرف")).Ok);
        var tracked = await svc.TrackAsync("SHP-1001", "4567");
        Assert.Equal("مسلَّمة", tracked!.Status);

        Assert.False((await svc.UndoAsync(s.Id, " ", "مشرف")).Ok);
        Assert.True((await svc.UndoAsync(s.Id, "تسليم خاطئ", "مشرف")).Ok);
        var after = await svc.TrackAsync("SHP-1001", "4567");
        Assert.Equal("محمّلة", after!.Status);
        Assert.Null(after.DeliveredAtUtc);
        Assert.Equal(1, await db.Shipments.CountAsync());
    }

    [Fact]
    public void Five_wrong_attempts_lock_the_device_for_an_hour()
    {
        var now = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);
        var device = "test-device-" + Guid.NewGuid().ToString("N");
        for (var i = 0; i < 5; i++)
        {
            Assert.False(ShipmentTrackingService.IsLocked(device, now));
            ShipmentTrackingService.RecordFailure(device, now);
        }
        Assert.True(ShipmentTrackingService.IsLocked(device, now));
        Assert.False(ShipmentTrackingService.IsLocked(device, now.AddHours(1).AddMinutes(1)));
    }
}
