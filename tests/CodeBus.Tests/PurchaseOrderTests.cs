using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٠ — أوامر الشراء: ترقيم متسلسل، استلام يُغلق الأمر مرة واحدة، وإلغاء بقيد عكسي لا بالحذف.
/// </summary>
public class PurchaseOrderTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, PurchaseOrderService Svc, int SupplierId)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "PO", Name = "مكتب المشتريات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPO", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        var supplier = new Supplier { Name = "مورد الفحص", Phone = "01000000000", IsActive = true };
        db.Suppliers.Add(supplier);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPO", Role.Owner, "اختبار", office.Id);
        var svc = new PurchaseOrderService(db, fx.Clock, new AuditService(db, fx.Clock));
        return (fx, db, actor, svc, supplier.Id);
    }

    [Fact(DisplayName = "أمر شراء: ترقيم، استلام مرة واحدة، وإلغاء بلا حذف")]
    public async Task Order_Numbers_Receives_And_Cancels()
    {
        var (fx, db, actor, svc, supplierId) = await Setup();
        await using var _fx = fx; await using var _db = db;

        var first = await svc.AddAsync(actor, supplierId, "2026-12-25", "2027-01-05", 1500m, "قطع غيار");
        Assert.True(first.Succeeded, first.Error);
        Assert.Equal("PO-2026-0001", first.Value!.Number);
        Assert.Equal("open", first.Value.Status);

        var second = await svc.AddAsync(actor, supplierId, null, null, 500m, null);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal("PO-2026-0002", second.Value!.Number);

        // الاستلام يُغلق الأمر، والثاني مرة ثانية مرفوض
        var received = await svc.ReceiveAsync(actor, first.Value.Id);
        Assert.True(received.Succeeded, received.Error);
        Assert.Equal("received", received.Value!.Status);
        Assert.NotNull(received.Value.ReceivedAtUtc);
        var again = await svc.ReceiveAsync(actor, first.Value.Id);
        Assert.False(again.Succeeded);
        Assert.Equal("already_received", again.Code);

        // الإلغاء يعلّم ملغى ولا يحذف السطر
        var cancelled = await svc.CancelAsync(actor, second.Value.Id);
        Assert.True(cancelled.Succeeded, cancelled.Error);
        Assert.Equal("cancelled", cancelled.Value!.Status);
        var cancelTwice = await svc.CancelAsync(actor, second.Value.Id);
        Assert.False(cancelTwice.Succeeded);
        Assert.Equal("already_cancelled", cancelTwice.Code);

        var rows = await svc.ListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("received", rows.Single(r => r.Number == "PO-2026-0001").Status);
        Assert.Equal("cancelled", rows.Single(r => r.Number == "PO-2026-0002").Status);

        // مبلغ غير موجب أو مورد غير موجود يُرفض
        Assert.False((await svc.AddAsync(actor, supplierId, null, null, 0m, null)).Succeeded);
        Assert.False((await svc.AddAsync(actor, 99999, null, null, 100m, null)).Succeeded);
    }
}
