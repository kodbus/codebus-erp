using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤١ — إشعارات الموردين: الدائن يُنقص المستحق والمدين يزيده بلا خزينة وبلا قيد،
/// والإلغاء بقيد عكسي يُخرجه من الرصيد ويُبقي أثره.
/// </summary>
public class SupplierNoteTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, SupplierService Svc, int SupplierId)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 13, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SN", Name = "مكتب الموردين", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerSN", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerSN", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var svc = new SupplierService(db, fx.Clock, audit, treasury);
        var supplier = await svc.SaveAsync(actor, 0, "مورد الإشعارات", "قطع", "01000000000", null);
        Assert.True(supplier.Succeeded, supplier.Error);
        return (fx, db, actor, svc, supplier.Value!.Id);
    }

    [Fact(DisplayName = "إشعار دائن يُنقص المستحق، ومدين يزيده، والإلغاء يعيد الرصيد")]
    public async Task Notes_Adjust_Balance_And_Cancel_Restores()
    {
        var (fx, db, actor, svc, supplierId) = await Setup();
        await using var _fx = fx; await using var _db = db;

        var invoices = new PurchaseInvoiceService(db, fx.Clock, new AuditService(db, fx.Clock));
        var inv = await invoices.AddAsync(actor, supplierId, "A-1", "2026-12-20", "قطع", "1130", 1000m, null);
        Assert.True(inv.Succeeded, inv.Error);

        var before = (await svc.ListAsync()).Single(s => s.Id == supplierId);
        Assert.Equal(1000m, before.Balance);

        var credit = await svc.AddNoteAsync(actor, supplierId, "credit", 200m, "2026-12-22", "مرتجع قطع");
        Assert.True(credit.Succeeded, credit.Error);
        var afterCredit = (await svc.ListAsync()).Single(s => s.Id == supplierId);
        Assert.Equal(800m, afterCredit.Balance);

        var debit = await svc.AddNoteAsync(actor, supplierId, "debit", 50m, "2026-12-23", "فرق سعر");
        Assert.True(debit.Succeeded, debit.Error);
        Assert.Equal(850m, (await svc.ListAsync()).Single(s => s.Id == supplierId).Balance);

        // الإلغاء بقيد عكسي: يخرج من الرصيد ويبقى في السجل
        var cancel = await svc.CancelNoteAsync(actor, credit.Value!.Id);
        Assert.True(cancel.Succeeded, cancel.Error);
        Assert.Equal(1050m, (await svc.ListAsync()).Single(s => s.Id == supplierId).Balance);
        var recent = await svc.RecentNotesAsync();
        Assert.Contains(recent, n => n.Id == credit.Value.Id && n.Cancelled);
        Assert.False((await svc.CancelNoteAsync(actor, credit.Value.Id)).Succeeded);

        // المبلغ والسبب مطلوبان
        Assert.False((await svc.AddNoteAsync(actor, supplierId, "credit", 0m, null, "سبب")).Succeeded);
        Assert.False((await svc.AddNoteAsync(actor, supplierId, "credit", 10m, null, "")).Succeeded);
    }
}
