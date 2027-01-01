using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تسليم الوردية (أمر المالك ٢٥ ديسمبر 251968789): مبلغ إقفال الوردية يصبح عرضًا للوردية التالية
/// في نفس المكتب، وتستلمه بزر واحد فيصبح فكة افتتاحها — برقم تسلسلي، وبلا استلام مرتين.
/// </summary>
public class ShiftHandoverChainTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, ShiftService Svc, Actor Owner, Office Office)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "HC", Name = "مكتب التسليم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "hcOwner", FullName = "الحاج محمود", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var manager = new AppUser { UserName = "hcMgr", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(owner, manager);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var svc = new ShiftService(db, new TreasuryService(db, fx.Clock, audit), audit, fx.Clock);
        return (fx, db, svc, new Actor(owner.Id, "hcOwner", Role.Owner, "اختبار", office.Id), office);
    }

    [Fact(DisplayName = "إقفال ٦٠٠ ⇒ عرض تسليم ⇒ استلام ⇒ فتح التالية بـ٦٠٠ والفرق صفر، ولا استلام مرتين")]
    public async Task Close_Offers_Next_Shift_Receives_And_Difference_Is_Zero()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        Assert.True((await svc.OpenAsync(office.Id, 0m, owner)).Succeeded);
        var closed = await svc.CloseAsync(office.Id, 600m, "تسليم كامل للوردية التالية", null, "وردية صباحية", owner);
        Assert.True(closed.Succeeded, closed.Error);

        var pending = await svc.PendingHandoverAsync(office.Id);
        Assert.NotNull(pending);
        Assert.Equal(600m, pending!.Amount);
        Assert.Equal("offered", pending.Status);
        Assert.StartsWith("HND-2026-", pending.Number);

        // تنبيه للمالك والمدير ببقاء المبلغ معلّقًا
        var notes = await db.UserNotifications.AsNoTracking().ToListAsync();
        Assert.Equal(2, notes.Count);
        Assert.All(notes, n => Assert.Contains("تسليم وردية معلّق", n.Title));

        // الوردية التالية تُفتح بصفر ثم تستلم
        Assert.True((await svc.OpenAsync(office.Id, 0m, owner)).Succeeded);
        var received = await svc.ReceiveHandoverAsync(pending.Id, owner);
        Assert.True(received.Succeeded, received.Error);
        Assert.Equal(600m, received.Value);

        var open = await svc.CurrentAsync(office.Id);
        Assert.NotNull(open);
        Assert.Equal(600m, open!.OpeningFloat);
        Assert.Null(await svc.PendingHandoverAsync(office.Id));

        // لا استلام مرتين
        var again = await svc.ReceiveHandoverAsync(pending.Id, owner);
        Assert.False(again.Succeeded);
        Assert.Equal("already_received", again.Code);
        Assert.Equal(600m, (await svc.CurrentAsync(office.Id))!.OpeningFloat);

        // الإقفال التالي: المتوقع ٦٠٠ والمسلَّم ٦٠٠ ⇒ الفرق صفر
        var second = await svc.CloseAsync(office.Id, 600m, null, null, null, owner);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(0m, second.Value);

        // رقم التسليم يظهر في كشف الورديتين
        // الوردية الثانية: تسليم وصلها (مستلَم) + تسليمها هي للوردية التالية (عرض جديد)
        var handovers = await svc.HandoversForShiftAsync(open.Id);
        Assert.Equal(2, handovers.Count);
        var incoming = handovers.Single(h => h.ToShiftId == open.Id);
        Assert.Equal(pending.Number, incoming.Number);
        Assert.Equal("received", incoming.Status);
        Assert.Equal(600m, incoming.Amount);
        Assert.Equal(open.Id, handovers.Single(h => h.FromShiftId == open.Id).FromShiftId);
    }

    [Fact(DisplayName = "لا استلام بلا وردية مفتوحة، والرقم يتسلسل مع كل تسليم")]
    public async Task Receive_Needs_Open_Shift_And_Numbers_Are_Sequential()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        Assert.True((await svc.OpenAsync(office.Id, 0m, owner)).Succeeded);
        Assert.True((await svc.CloseAsync(office.Id, 100m, "تسليم أول", null, null, owner)).Succeeded);
        var first = await svc.PendingHandoverAsync(office.Id);
        Assert.NotNull(first);

        // بلا وردية مفتوحة: يُرفض الاستلام
        var noShift = await svc.ReceiveHandoverAsync(first!.Id, owner);
        Assert.False(noShift.Succeeded);
        Assert.Equal("no_open_shift", noShift.Code);

        Assert.True((await svc.OpenAsync(office.Id, 0m, owner)).Succeeded);
        Assert.True((await svc.ReceiveHandoverAsync(first.Id, owner)).Succeeded);
        Assert.True((await svc.CloseAsync(office.Id, 100m, "تسليم ثانٍ", null, null, owner)).Succeeded);
        var second = await svc.PendingHandoverAsync(office.Id);
        Assert.NotNull(second);
        Assert.NotEqual(first.Number, second!.Number);
        Assert.EndsWith("0002", second.Number);
    }

    [Fact(DisplayName = "إقفال بصفر لا يُنشئ تسليمًا معلّقًا")]
    public async Task Zero_Close_Offers_Nothing()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        Assert.True((await svc.OpenAsync(office.Id, 0m, owner)).Succeeded);
        Assert.True((await svc.CloseAsync(office.Id, 0m, null, null, null, owner)).Succeeded);
        Assert.Null(await svc.PendingHandoverAsync(office.Id));
        Assert.Empty(await db.UserNotifications.AsNoTracking().ToListAsync());
    }
}
