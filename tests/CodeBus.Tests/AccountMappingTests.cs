using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر main ٢٧ ديسمبر (دليل الحسابات): أكواد خزائن المكاتب (1010-NN) حسابات حقيقية،
/// فيجب أن تُسمّى في ميزان المراجعة ولو كان المكتب موقوفًا، وأن تُقبل في القيد اليدوي،
/// وأن يُرفض القيد على حساب غير معرّف فعلًا.
/// </summary>
public class AccountMappingTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, Actor owner, AccountingService svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "AM", Name = "مكتب الربط", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerAM", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerAM", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var svc = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        return (fx, db, actor, svc);
    }

    [Fact(DisplayName = "ميزان المراجعة: خزينة مكتب موقوف تظهر باسمها لا «حساب غير معرّف»")]
    public async Task Trial_names_cashbox_of_inactive_office()
    {
        var (fx, db, owner, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var off = new Office { Code = "OFX", Name = "مكتب فحص ١", IsActive = false, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(off);
        await db.SaveChangesAsync();

        var code = AccountingService.OfficeCashCode(off.Id);
        var e = new JournalEntry
        {
            EntryDate = "2026-12-27", CreatedAtUtc = fx.Clock.UtcNow, Memo = "قيد على خزينة مكتب موقوف",
            SourceType = "manual", CreatedBy = "ownerAM", Reference = "JE-TEST-1",
            Lines = new List<JournalLine>
            {
                new() { AccountCode = code, Debit = 50m, Credit = 0m },
                new() { AccountCode = "4010", Debit = 0m, Credit = 50m }
            }
        };
        db.JournalEntries.Add(e);
        await db.SaveChangesAsync();

        var trial = await svc.TrialBalanceRangeAsync(null, null);
        var row = trial.Rows.FirstOrDefault(r => r.Code == code);
        Assert.NotNull(row);
        Assert.Equal("خزينة مكتب فحص ١", row!.Name);
        Assert.DoesNotContain(trial.Rows, r => r.Name == "حساب غير معرّف");
    }

    [Fact(DisplayName = "القيد اليدوي: يقبل كود خزينة مكتب، ويرفض حسابًا غير معرّف فعلًا")]
    public async Task Manual_entry_accepts_office_cash_and_rejects_unknown()
    {
        var (fx, db, owner, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var officeId = owner.OfficeId ?? 1;
        var officeCode = AccountingService.OfficeCashCode(officeId);

        var ok = await svc.AddEntryAsync(owner, "2026-12-27", "قيد على خزينة المكتب",
            new[] { (officeCode, 100m, 0m, (string?)null), ("4010", 0m, 100m, (string?)null) });
        Assert.True(ok.Succeeded, ok.Error);

        var bad = await svc.AddEntryAsync(owner, "2026-12-27", "حساب وهمي",
            new[] { ("9999", 100m, 0m, (string?)null), ("4010", 0m, 100m, (string?)null) });
        Assert.False(bad.Succeeded);
        Assert.Equal("unknown_account", bad.Code);
    }
}
