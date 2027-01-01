using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قرار المالك ٢٥ ديسمبر: مال المكتب المستلم يظهر سطرًا مستقلًا **داخل المتوقع** في وردية المكتب المستلم،
/// وتُقفل الوردية على نقدها كله — لا للعلم فقط.
/// </summary>
public class ShiftReceivedTests
{
    [Fact(DisplayName = "تحويل ٥٠٠ من مكتب أ إلى مكتب ب: يظهر «مستلم من مكاتب» داخل المتوقع، والوردية تُقفل على ٦٠٠ بلا فرق")]
    public async Task Received_From_Other_Office_Is_Inside_Expected_And_Closes_Clean()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var a = new Office { Code = "RA", Name = "مكتب أ", IsActive = true, CreatedAtUtc = now };
        var b = new Office { Code = "RB", Name = "مكتب ب", IsActive = true, CreatedAtUtc = now };
        db.Offices.AddRange(a, b);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerR", Role.Owner, "اختبار");

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var shifts = new ShiftService(db, treasury, audit, fx.Clock);

        // وردية مكتب ب بفكة ١٠٠
        Assert.True((await shifts.OpenAsync(b.Id, 100m, actor)).Succeeded);

        // مكتب أ يحوّل ٥٠٠ نقدًا إلى مكتب ب
        var transfer = await treasury.TransferAsync(actor, a.Id, b.Id, 500m, 0m, 0m, "توريد نقدية");
        Assert.True(transfer.Succeeded, transfer.Error);

        var money = await shifts.ShiftMoneyAsync(b.Id, now, 100m);
        Assert.Equal(500m, money.In);                       // الداخل يشمل المستلم
        Assert.Equal(500m, money.ReceivedFromOffices);       // ويظهر سطرًا مستقلًا
        Assert.Equal(0m, money.ReceivedFromEmployees);
        Assert.Equal(600m, money.Net);                       // الفكة ١٠٠ + الداخل ٥٠٠

        // الإقفال على النقدية كاملة: ٦٠٠ ← لا فرق
        var closed = await shifts.CloseAsync(b.Id, 600m, null, "أمين الخزينة", null, actor);
        Assert.True(closed.Succeeded, closed.Error);
        Assert.Equal(0m, closed.Value);
    }

    [Fact(DisplayName = "تحويل بين موظفين داخل المكتب: يظهر «مستلم من موظفين» داخل المتوقع")]
    public async Task Received_From_Employee_Is_Separated()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "RE", Name = "مكتب موظفين", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerE", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerE", Role.Owner, "اختبار", office.Id);

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var shifts = new ShiftService(db, treasury, audit, fx.Clock);
        Assert.True((await shifts.OpenAsync(office.Id, 0m, actor)).Succeeded);

        // قبض من موظف (تحويل بين الموظفين) على مكتب الوردية
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = now.AddMinutes(5), Direction = LedgerDirection.In, Amount = 250m, Method = "cash",
            Category = EmployeeTreasuryService.EmployeeTransferCategory, Description = "توريد من الموظف",
            UserId = owner.Id, ReferenceNumber = "EMP-T1", OfficeId = office.Id
        });
        await db.SaveChangesAsync();

        var money = await shifts.ShiftMoneyAsync(office.Id, now, 0m);
        Assert.Equal(250m, money.ReceivedFromEmployees);
        Assert.Equal(0m, money.ReceivedFromOffices);
        Assert.Equal(250m, money.Net);
    }
}
