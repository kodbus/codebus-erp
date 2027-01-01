using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٣٨ — متابعة العملاء: إضافة بمرحلة وموعد إجراء تالٍ، وتمييز المتأخر عن المستحق اليوم،
/// وتحديث المرحلة. لا تُحرّك مالًا ولا تُرحّل قيدًا.
/// </summary>
public class FollowUpTests
{
    [Fact(DisplayName = "متابعة عميل: إضافة ثم تصنيف متأخر/مستحق اليوم ثم تحديث المرحلة")]
    public async Task FollowUp_Adds_Flags_And_Updates()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "FU", Name = "مكتب المتابعة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerFU", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerFU", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var svc = new FollowUpService(db, fx.Clock, audit);

        var late = await svc.CreateAsync(actor, null, "مدرسة النيل", "01000000001", "lead", null,
            "اتصال", "2026-12-20", "مهتم برحلة يومية");
        Assert.True(late.Succeeded, late.Error);
        var due = await svc.CreateAsync(actor, null, "شركة الدلتا", "01000000002", "quoted", null,
            "متابعة العرض", "2026-12-25", null);
        Assert.True(due.Succeeded, due.Error);
        var noDate = await svc.CreateAsync(actor, null, "عميل بلا موعد", null, "contacted", null, null, null, null);
        Assert.True(noDate.Succeeded, noDate.Error);

        var rows = await svc.ListAsync(actor, "all");
        Assert.Equal(3, rows.Count);
        Assert.True(rows.Single(r => r.Item.Name == "مدرسة النيل").Overdue);
        Assert.True(rows.Single(r => r.Item.Name == "شركة الدلتا").DueToday);
        Assert.False(rows.Single(r => r.Item.Name == "عميل بلا موعد").Overdue);
        Assert.False(rows.Single(r => r.Item.Name == "عميل بلا موعد").DueToday);

        // فلترة بالمرحلة
        var leads = await svc.ListAsync(actor, "lead");
        Assert.Single(leads);
        Assert.Equal("مدرسة النيل", leads[0].Item.Name);

        // تحديث: إغلاق الصفقة يُخرجها من المتأخر
        var upd = await svc.UpdateAsync(actor, late.Value!.Id, "won", "تم التعاقد", null, "اتفقنا", null);
        Assert.True(upd.Succeeded, upd.Error);
        var after = await svc.ListAsync(actor, "all");
        var won = after.Single(r => r.Item.Id == late.Value.Id);
        Assert.Equal("won", won.Item.Stage);
        Assert.False(won.Overdue);
        Assert.Equal("اتفقنا", won.Item.Note);

        // الإسناد إلى مندوب: يُحفظ ويظهر في القائمة
        var assigned = await svc.CreateAsync(actor, null, "عميل بمنـدوب", "01000000003", "lead", owner.Id, "زيارة", "2026-12-26", null);
        Assert.True(assigned.Succeeded, assigned.Error);
        Assert.Equal(owner.Id, assigned.Value!.AssignedUserId);
        Assert.Equal("المالك", assigned.Value.AssignedName);
        var reassigned = await svc.UpdateAsync(actor, assigned.Value.Id, null, null, null, null, null);
        Assert.True(reassigned.Succeeded, reassigned.Error);
        Assert.Equal(owner.Id, reassigned.Value!.AssignedUserId);

        // الاسم القصير مرفوض
        var bad = await svc.CreateAsync(actor, null, "x", null, "lead", null, null, null, null);
        Assert.False(bad.Succeeded);
    }
}
