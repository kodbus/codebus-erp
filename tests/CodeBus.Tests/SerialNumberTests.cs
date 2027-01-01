using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class SerialNumberTests
{
    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-serial-" + Guid.NewGuid().ToString("N") + ".db")
            .Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc); }

    [Fact]
    public async Task Rejects_serials_on_a_part_not_tracked_by_serial()
    {
        using var db = Db();
        var part = new Part { Name = "فلتر", TrackingType = "none", Quantity = 0 };
        db.Parts.Add(part); await db.SaveChangesAsync();
        var svc = new SerialNumberService(db, new Clock());
        var (added, _, error) = await svc.AddRangeAsync(part.Id, "SN-1", null);
        Assert.Equal(0, added);
        Assert.NotNull(error);
    }

    [Fact]
    public async Task Adds_unique_serials_and_skips_duplicates()
    {
        using var db = Db();
        var part = new Part { Name = "بطارية", TrackingType = "serial", Quantity = 0 };
        db.Parts.Add(part); await db.SaveChangesAsync();
        var svc = new SerialNumberService(db, new Clock());
        var (added, skipped, error) = await svc.AddRangeAsync(part.Id, "SN-1\nSN-2\nSN-1", null);
        Assert.Null(error);
        Assert.Equal(2, added);
        // المكرر داخل نفس الإدخال يُطهَّر قبل الإضافة، فلا يُحتسب متخطّى.
        Assert.Equal(0, skipped);
        var rows = await svc.ListAsync(part.Id);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("available", r.Status));
        // إضافة نفس الرقم مرة أخرى لا تُكرّره.
        var (added2, skipped2, _) = await svc.AddRangeAsync(part.Id, "SN-2", null);
        Assert.Equal(0, added2);
        Assert.Equal(1, skipped2);
    }

    [Fact]
    public async Task Status_changes_instead_of_deleting()
    {
        using var db = Db();
        var part = new Part { Name = "إطار", TrackingType = "serial", Quantity = 0 };
        db.Parts.Add(part); await db.SaveChangesAsync();
        var svc = new SerialNumberService(db, new Clock());
        await svc.AddRangeAsync(part.Id, "SN-9", null);
        var row = (await svc.ListAsync(part.Id)).Single();
        Assert.True(await svc.SetStatusAsync(row.Id, "issued"));
        var after = (await svc.ListAsync(part.Id)).Single();
        Assert.Equal("issued", after.Status);
        Assert.Equal(1, await db.PartSerials.CountAsync());
    }
}
