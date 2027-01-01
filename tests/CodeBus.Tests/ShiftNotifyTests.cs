using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب المالك ٢٧ ديسمبر: «تنبيه الفرق قبل التقفيل» — إشعار للفريق قبل إقفال الوردية،
/// لا يمسّ رصيدًا ولا يقفل شيئًا، ويُقيَّد في السجل.
/// </summary>
public class ShiftNotifyTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, Actor owner, Office office, ShiftService shifts)> SetupAsync(bool openShift = true)
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SH", Name = "مكتب الوردية", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerSH", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerSH", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var shifts = new ShiftService(db, new TreasuryService(db, fx.Clock, audit), audit, fx.Clock);
        if (openShift) Assert.True((await shifts.OpenAsync(office.Id, 500m, actor)).Succeeded);
        return (fx, db, actor, office, shifts);
    }

    [Fact(DisplayName = "تنبيه قبل التقفيل: إشعار للمكتب بالوقت، وسطر سجل، وبلا أي تغيير في الوردية")]
    public async Task Notify_before_close_raises_notice()
    {
        var (fx, db, owner, office, shifts) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var before = await shifts.CurrentAsync(office.Id);
        Assert.NotNull(before);
        var r = await shifts.NotifyClosingSoonAsync(office.Id, 15, owner);
        Assert.True(r.Succeeded, r.Error);

        var n = await db.OwnerNotifications.AsNoTracking().OrderByDescending(x => x.Id).FirstAsync();
        Assert.Equal("shift_close", n.Kind);
        Assert.Equal(office.Id, n.OfficeId);
        Assert.Contains("15", n.Title);
        Assert.Contains("راجعوا حركاتكم", n.Detail);

        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "تنبيه قبل التقفيل").FirstAsync();
        Assert.Contains("مكتب الوردية", log.Details);

        // الوردية كما هي: مفتوحة، ولم تُقفل.
        var after = await shifts.CurrentAsync(office.Id);
        Assert.NotNull(after);
        Assert.Equal(before!.Id, after!.Id);
        Assert.True(after.IsOpen);
    }

    [Fact(DisplayName = "تنبيه قبل التقفيل: بلا وردية مفتوحة يُرفض، ومكتب خارج النطاق يُرفض")]
    public async Task Notify_requires_open_shift_and_scope()
    {
        var (fx, db, owner, office, shifts) = await SetupAsync(openShift: false);
        await using var _fx = fx;
        await using var _db = db;

        var noShift = await shifts.NotifyClosingSoonAsync(office.Id, 15, owner);
        Assert.False(noShift.Succeeded);
        Assert.Equal("no_shift", noShift.Code);

        var other = new Office { Code = "SX", Name = "مكتب آخر", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(other);
        await db.SaveChangesAsync();
        var clerk = new Actor(owner.UserId + 50, "clerkSX", Role.BookingClerk, "اختبار", other.Id);
        var denied = await shifts.NotifyClosingSoonAsync(office.Id, 15, clerk);
        Assert.False(denied.Succeeded);
        Assert.Equal("forbidden", denied.Code);
    }
}
