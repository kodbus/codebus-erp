using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>سجل تسليم الوردية: من فتح، من أقفل، من استلم، الملاحظات، والفرق — ولا حذف بل إلغاء بقيد عكسي.</summary>
public class ShiftHandoverTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, ShiftService Svc, Actor Owner, Office Office)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SO", Name = "مكتب الوردية", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var user = new AppUser { UserName = "shiftOwner", FullName = "حاج محمود", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var svc = new ShiftService(db, new TreasuryService(db, fx.Clock, audit), audit, fx.Clock);
        return (fx, db, svc, new Actor(user.Id, "shiftOwner", Role.Owner, "اختبار"), office);
    }

    [Fact(DisplayName = "إقفال الوردية يحفظ من أقفل ومن استلم والملاحظات والفرق")]
    public async Task Close_shift_records_receiver_notes_and_difference()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var opened = await svc.OpenAsync(office.Id, 100m, owner);
        Assert.True(opened.Succeeded, opened.Error);

        var closed = await svc.CloseAsync(office.Id, 90m, "عجز 10", "أمين الخزينة", "تسليم وردية المساء", owner);
        Assert.True(closed.Succeeded, closed.Error);
        Assert.Equal(-10m, closed.Value);

        var row = (await svc.HistoryAsync(office.Id)).Single();
        Assert.Equal("حاج محمود", row.UserName);
        Assert.Equal("حاج محمود", row.ClosedBy);
        Assert.Equal("أمين الخزينة", row.ReceivedBy);
        Assert.Equal("تسليم وردية المساء", row.Notes);
        Assert.Equal("عجز 10", row.Reason);
        Assert.False(row.IsVoid);
    }

    [Fact(DisplayName = "الإلغاء قيد عكسي على السجل: لا يُحذف السطر ويُحفظ السبب ومن ألغى")]
    public async Task Void_keeps_row_and_records_reason()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        await svc.OpenAsync(office.Id, 0m, owner);
        await svc.CloseAsync(office.Id, 0m, null, null, null, owner);
        var row = (await svc.HistoryAsync(office.Id)).Single();

        var voided = await svc.VoidAsync(row.Id, "أُقفلت بالخطأ", owner);
        Assert.True(voided.Succeeded, voided.Error);
        var after = (await svc.HistoryAsync(office.Id)).Single();
        Assert.True(after.IsVoid);
        Assert.Equal("أُقفلت بالخطأ", after.VoidReason);
        Assert.Equal("حاج محمود", after.VoidBy);
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("SELECT 1") is var _ ? (await svc.HistoryAsync(office.Id)).Count : 0);
    }

    [Fact(DisplayName = "تقرير المطابقة يعرض كود حساب الخزنة نفسه (1010-NN) لا الأب 1010")]
    public async Task Recon_rows_use_box_account_code()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), new SettingsService(db));
        await new TreasuryService(db, fx.Clock, new AuditService(db, fx.Clock))
            .AddManualEntryAsync(owner, LedgerDirection.In, 100m, "تحصيل", "حركة اختبار", office.Id);
        var rows = await accounting.ReconcileByOfficeAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.StartsWith("1010-", r.AccountCode));
        Assert.Contains(rows, r => r.AccountCode == AccountingService.OfficeCashCode(office.Id));
    }

    [Fact(DisplayName = "فرق نقدي بلا سبب مكتوب يُرفض")]
    public async Task Difference_requires_written_reason()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        await svc.OpenAsync(office.Id, 50m, owner);
        var closed = await svc.CloseAsync(office.Id, 40m, null, "المستلم", null, owner);
        Assert.False(closed.Succeeded);
        Assert.Equal("reason_required", closed.Code);
    }
}
