using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الموردون: الرصيد = الفواتير − الدفعات، والدفعة غير الموجبة مرفوضة، والإلغاء بقيد عكسي يُخرج الفاتورة من الرصيد.</summary>
public class SupplierTests
{
    [Fact(DisplayName = "الموردون: الرصيد والدفعات والإلغاء بقيد عكسي")]
    public async Task Supplier_Balance_Payment_And_Cancel()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;

        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var suppliers = new SupplierService(db, fx.Clock, audit, treasury);
        var invoices = new PurchaseInvoiceService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار", office.Id);

        var created = await suppliers.SaveAsync(actor, 0, "مورد قطع الغيار", "قطع غيار", "01000000000", null);
        Assert.True(created.Succeeded, created.Error);
        var supplierId = created.Value!.Id;

        var inv1 = await invoices.AddAsync(actor, supplierId, "A-1", null, "قطع غيار", "1010", 1000m, null);
        Assert.True(inv1.Succeeded, inv1.Error);
        var inv2 = await invoices.AddAsync(actor, supplierId, "A-2", null, "قطع غيار", "1010", 500m, null);
        Assert.True(inv2.Succeeded, inv2.Error);

        var bad = await invoices.AddAsync(actor, supplierId, "A-3", null, null, "1010", 0m, null);
        Assert.False(bad.Succeeded);

        var paid = await suppliers.PayAsync(actor, supplierId, 400m, "نقدي", null);
        Assert.True(paid.Succeeded, paid.Error);

        var row = (await suppliers.ListAsync()).Single(r => r.Id == supplierId);
        Assert.Equal(2, row.Invoices);
        Assert.Equal(1500m, row.Buys);
        Assert.Equal(400m, row.Pays);
        Assert.Equal(1100m, row.Balance);

        var zero = await suppliers.PayAsync(actor, supplierId, 0m, "نقدي", null);
        Assert.False(zero.Succeeded);

        var cancel = await invoices.CancelAsync(actor, inv2.Value!.Id);
        Assert.True(cancel.Succeeded, cancel.Error);
        var afterCancel = (await suppliers.ListAsync()).Single(r => r.Id == supplierId);
        Assert.Equal(1000m, afterCancel.Buys);
        Assert.Equal(600m, afterCancel.Balance);
        Assert.Contains(await invoices.ListAsync(), i => i.Id == inv2.Value!.Id && i.Cancelled);
    }
}
