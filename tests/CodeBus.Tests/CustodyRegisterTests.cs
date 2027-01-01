using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٨ — سجل العهد: صف لكل موظف يجمع ما بيده من حركات الخزينة مع طلبات تسوية العهدة
/// المعتمدة والمعلّقة، بلا رصيد مخزَّن.
/// </summary>
public class CustodyRegisterTests
{
    [Fact(DisplayName = "سجل العهد: ما بيد الموظف + التسويات المعتمدة والمعلّقة في صف واحد")]
    public async Task Register_Joins_Holding_With_Settlement_Requests()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CU", Name = "مكتب العهد", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var holder = new AppUser { UserName = "holderCU", FullName = "موظف العهدة", PasswordHash = "x", Role = Role.Supervisor, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var owner = new AppUser { UserName = "ownerCU", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(holder, owner);
        await db.SaveChangesAsync();

        // حركة قبض بيد الموظف: ٨٠٠ داخل
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow.AddHours(-3), Direction = LedgerDirection.In, Amount = 800m,
            Category = "تحصيل", Description = "تحصيل بيد الموظف", UserId = holder.Id, EmployeeId = holder.Id,
            ReferenceNumber = "T-CU-1", OfficeId = office.Id, Method = "cash"
        });
        // و٥٠٠ خرجت منه
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow.AddHours(-2), Direction = LedgerDirection.Out, Amount = 500m,
            Category = "تسليم نقدية", Description = "تسليم للفرع", UserId = holder.Id, EmployeeId = holder.Id,
            ReferenceNumber = "T-CU-2", OfficeId = office.Id, Method = "cash"
        });
        // طلب تسوية عهدة معتمد ٢٠٠ ومعلّق ١٠٠
        db.ApprovalRequests.AddRange(
            new ApprovalRequest { Kind = ApprovalService.Custody, Title = "تسوية عهدة وقود", Amount = 200m, OfficeId = office.Id,
                RequestedByUserId = holder.Id, RequestedByName = holder.FullName, RequestedAtUtc = fx.Clock.UtcNow.AddHours(-1),
                Status = "approved", RequiredLevels = 1, ApprovalsCount = 1, Reference = "AP-1", PostedAtUtc = fx.Clock.UtcNow.AddMinutes(-30) },
            new ApprovalRequest { Kind = ApprovalService.Custody, Title = "تسوية عهدة صيانة", Amount = 100m, OfficeId = office.Id,
                RequestedByUserId = holder.Id, RequestedByName = holder.FullName, RequestedAtUtc = fx.Clock.UtcNow,
                Status = "pending", RequiredLevels = 1, ApprovalsCount = 0, Reference = "AP-2" });
        await db.SaveChangesAsync();

        var actor = new Actor(owner.Id, "ownerCU", Role.Owner, "اختبار", office.Id);
        var svc = new CustodyRegisterService(db, fx.Clock);
        var rows = await svc.RegisterAsync(actor);
        var row = Assert.Single(rows);
        Assert.Equal(holder.Id, row.UserId);
        Assert.Equal(300m, row.Holding);      // ٨٠٠ − ٥٠٠
        Assert.Equal(200m, row.Settled);
        Assert.Equal(100m, row.Pending);
        Assert.Equal(1, row.PendingCount);
        Assert.Equal("تسوية عهدة وقود", row.LastSettledTitle);
    }
}
