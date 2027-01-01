using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٣٢ — الإشعارات الدائنة والمدينة: ترقيم مستقل لكل نوع، تسوية على فاتورة بلا تجاوز إجماليها،
/// وبلا حركة خزينة، والإلغاء بالسبب لا بالحذف.
/// </summary>
public class CreditNoteTests
{
    [Fact(DisplayName = "إشعار دائن على فاتورة ثم إلغاؤه بالسبب، وإشعار مدين مستقل")]
    public async Task Credit_And_Debit_Notes_Issue_And_Cancel()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CN", Name = "مكتب الإشعارات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerCN", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerCN", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        var invoices = new SalesInvoiceService(db, fx.Clock, audit, settings);
        var notes = new CreditNoteService(db, fx.Clock, audit);

        var inv = (await invoices.CreateAsync(actor, office.Id, "شركة الأمل", null, null,
            new List<SalesInvoiceService.LineInput> { new() { Description = "تذاكر", Quantity = 2, UnitPrice = 500m } },
            0m, null, null, null)).Value!;
        Assert.Equal(1000m, inv.GrandTotal);

        // دائن على الفاتورة
        var credit = await notes.CreateAsync(actor, office.Id, "credit", inv.Id, null, 300m, "إلغاء رحلة");
        Assert.True(credit.Succeeded, credit.Error);
        Assert.Equal("CN-2026-0001", credit.Value!.Number);
        Assert.Equal("شركة الأمل", credit.Value.CustomerName);   // من الفاتورة

        // أكبر من إجمالي الفاتورة مرفوض، وبلا سبب مرفوض
        Assert.False((await notes.CreateAsync(actor, office.Id, "credit", inv.Id, null, 1200m, "سبب")).Succeeded);
        Assert.False((await notes.CreateAsync(actor, office.Id, "credit", inv.Id, null, 50m, "")).Succeeded);

        // مدين مستقل
        var debit = await notes.CreateAsync(actor, office.Id, "debit", null, "عميل نقدي", 150m, "فرق وزن");
        Assert.True(debit.Succeeded, debit.Error);
        Assert.Equal("DN-2026-0001", debit.Value!.Number);

        // لا حركة خزينة
        Assert.Equal(0, await db.TreasuryTransactions.CountAsync());

        // الإلغاء بالسبب ثم منع التكرار
        Assert.False((await notes.CancelAsync(actor, credit.Value.Id, "")).Succeeded);
        Assert.True((await notes.CancelAsync(actor, credit.Value.Id, "صدر بالخطأ")).Succeeded);
        var after = await db.CreditNotes.FirstAsync(n => n.Id == credit.Value.Id);
        Assert.Equal("cancelled", after.Status);
        Assert.Equal("صدر بالخطأ", after.CancelReason);
        Assert.False((await notes.CancelAsync(actor, credit.Value.Id, "مرة أخرى")).Succeeded);

        var list = await notes.ListAsync(actor);
        Assert.Equal(2, list.Count);
    }
}
