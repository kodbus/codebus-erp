using System.Reflection;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر: الإبطال بدل الحذف لبوليصة الشحن — تبقى أثرًا بسبب وفاعل ووقت،
/// تخرج من القوائم والعدّاد، ويُقيَّد مبلغها قيدًا عكسيًا في الخزينة فلا يبقى أثر مالي.
/// </summary>
public class ShipmentVoidTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, ShipmentService svc, TreasuryService treasury, Actor actor, int officeId)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "clerk2", FullName = "موظف حجز", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new ShipmentService(db, fx.Clock, audit), new TreasuryService(db, fx.Clock, audit),
            new Actor(user.Id, "clerk2", Role.BookingClerk, "اختبار", office.Id), office.Id);
    }

    [Fact(DisplayName = "إبطال البوليصة: تخرج من القوائم والعدّاد، تبقى أثرًا بسبب ووقت، والخزينة تعود صفرًا بقيد عكسي")]
    public async Task Void_Removes_From_Lists_And_Reverses_Treasury()
    {
        var (fx, db, svc, treasury, actor, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var before = await treasury.BalanceAsync(officeId);
        var added = await svc.AddAsync(actor, "فحص المرسل", "01000000001", "فحص المستلم", "01000000002", 1, 500m, true, null, null, "فحص");
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal(500m, await treasury.BalanceAsync(officeId) - before);
        Assert.Single(await svc.RecentAsync(50, officeId));

        var voided = await svc.VoidAsync(actor, added.Value!.Id, "بوليصة فحص تجريبية");
        Assert.True(voided.Succeeded, voided.Error);

        // ١) خرجت من القوائم والعدّاد
        Assert.Empty(await svc.RecentAsync(50, officeId));
        // ٢) لم تُحذف: الصف باقٍ موسومًا بالسبب والفاعل والوقت
        var row = await db.Shipments.AsNoTracking().FirstAsync(s => s.Id == added.Value!.Id);
        Assert.NotNull(row.VoidedAtUtc);
        Assert.Equal(actor.UserId, row.VoidedByUserId);
        Assert.Equal("بوليصة فحص تجريبية", row.VoidReason);
        // ٣) أثر الخزينة صفر: قيد عكسي بمثل المبلغ
        Assert.Equal(before, await treasury.BalanceAsync(officeId));
        // ٤) القيدان باقيان أثرًا (لا حذف)
        var refs = await db.TreasuryTransactions.AsNoTracking().Where(t => t.ReferenceNumber == row.Code).ToListAsync();
        Assert.Equal(2, refs.Count);
        Assert.Equal(500m, refs.Where(t => t.Direction == LedgerDirection.In).Sum(t => t.Amount));
        Assert.Equal(500m, refs.Where(t => t.Direction == LedgerDirection.Out).Sum(t => t.Amount));
        Assert.Equal(0m, refs.Sum(t => t.Direction == LedgerDirection.In ? t.Amount : -t.Amount));
        // ٥) أثر التدقيق مكتوب
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "Shipment" && a.EntityId == row.Code).ToListAsync();
        Assert.Contains(log, a => a.Action.Contains("إبطال"));
    }

    [Fact(DisplayName = "الإبطال محروس: غير من يسجّل البوليصات لا يستطيع، والإبطال الثاني يُرفض")]
    public async Task Void_Is_Guarded()
    {
        var (fx, db, svc, treasury, actor, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var added = await svc.AddAsync(actor, "فحص المرسل", null, "فحص المستلم", null, 1, 100m, false, null, null, null);
        Assert.True(added.Succeeded, added.Error);

        var accountant = new Actor(actor.UserId, "acc", Role.Accountant, "اختبار", officeId);
        var denied = await svc.VoidAsync(accountant, added.Value!.Id, "محاولة");
        Assert.False(denied.Succeeded);

        Assert.True((await svc.VoidAsync(actor, added.Value!.Id, "أول إبطال")).Succeeded);
        var again = await svc.VoidAsync(actor, added.Value!.Id, "ثانٍ");
        Assert.False(again.Succeeded);

        // إجراء الإبطال في المتحكم محروس بصلاحية تسجيل البوليصات
        var action = typeof(ShipmentsController).GetMethod("Void", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(action);
        var attrs = action!.GetCustomAttributes(typeof(CodeBus.Web.Infrastructure.RequireCapabilityAttribute), true);
        Assert.NotEmpty(attrs);
    }
}
