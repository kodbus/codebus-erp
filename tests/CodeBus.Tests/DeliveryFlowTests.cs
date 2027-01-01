using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تسليم النقدية بإيصال: يخرج من عهدة الموظف ويدخل خزينة المكتب، ويُسجَّل برقم تحويل واحد
/// يربط الطرفين ويُستخدم في الإيصال المطبوع. ويُرفض المبلغ الأكبر من العهدة برسالة عربية واضحة.
/// </summary>
public class DeliveryFlowTests
{
    private static async Task<(TestDb T, CodeBusDbContext Db, int OfficeId, int UserId, int HolderId)> Setup()
    {
        var t = new TestDb();
        var db = await t.CreateAsync();
        var office = new Office { Name = "مكتب تجربة", Code = "T1", IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var holder = new AppUser { UserName = "holder", FullName = "موظف التجربة", Role = Role.BookingClerk, OfficeId = office.Id, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        var owner = new AppUser { UserName = "owner-t", FullName = "المالك", Role = Role.Owner, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Users.AddRange(holder, owner);
        await db.SaveChangesAsync();
        // توريد ١٠٠ إلى عهدة الموظف
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = t.Clock.UtcNow.AddHours(-1), Direction = LedgerDirection.In, Amount = 100m,
            Category = "توريد موظف", Description = "توريد تجريبي", OfficeId = office.Id, EmployeeId = holder.Id, UserId = owner.Id
        });
        await db.SaveChangesAsync();
        return (t, db, office.Id, owner.Id, holder.Id);
    }

    [Fact(DisplayName = "قاعدة مقفولة: تسليم النقدية يخرج من العهدة ويدخل الخزينة برقم تحويل واحد")]
    public async Task Delivery_Moves_From_Holder_To_Office()
    {
        var (t, db, officeId, ownerId, holderId) = await Setup();
        await using var _ = t;
        var svc = new EmployeeTreasuryService(db, new AuditService(db, t.Clock), t.Clock);
        var actor = new Actor(ownerId, "owner-t", Role.Owner, "اختبار", null);

        var result = await svc.DeliverAsync(actor, holderId, officeId, 40m, "تجربة تسليم", default, "proof.png");
        Assert.True(result.Succeeded, result.Error);

        var rows = await db.TreasuryTransactions.AsNoTracking().Where(x => x.TransferId == result.Value).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.Direction == LedgerDirection.Out && r.EmployeeId == holderId && r.Amount == 40m);
        Assert.Contains(rows, r => r.Direction == LedgerDirection.In && r.OfficeId == officeId && r.Amount == 40m);
        Assert.Contains(rows, r => r.ProofPath == "proof.png");
    }

    [Fact(DisplayName = "قاعدة مقفولة: تسليم أكبر من العهدة يُرفض برسالة عربية مفهومة")]
    public async Task Delivery_Over_Holding_Is_Rejected()
    {
        var (t, db, officeId, ownerId, holderId) = await Setup();
        await using var _ = t;
        var svc = new EmployeeTreasuryService(db, new AuditService(db, t.Clock), t.Clock);
        var actor = new Actor(ownerId, "owner-t", Role.Owner, "اختبار", null);

        var result = await svc.DeliverAsync(actor, holderId, officeId, 500m, null, default, null);
        Assert.False(result.Succeeded);
        Assert.Contains("المبلغ أكبر من الذي بيده", result.Error);
    }
}
