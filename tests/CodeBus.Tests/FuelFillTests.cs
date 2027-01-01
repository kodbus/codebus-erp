using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تعبئات السوّار (بتروآب): القيد على حساب سولار الحافلات بمركز تكلفة الأتوبيس + عمولة، والطرف الآخر المورد.</summary>
public class FuelFillTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, FuelFillService Svc, Actor Owner, Bus Bus)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "PF", Name = "مكتب التفويل", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "pf", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(user);
        var bus = new Bus { Number = "7001", SeatCapacity = 50, BusType = "عادية", OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow, CostCenter = "CC-7001", PlateNumber = "1234 أ ب" };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();
        await new AccountService(db, fx.Clock).SeedAsync(new Actor(user.Id, "pf", Role.Owner, "اختبار"));
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        var svc = new FuelFillService(db, fx.Clock, audit, accounting);
        return (fx, db, svc, new Actor(user.Id, "pf", Role.Owner, "اختبار"), bus);
    }

    [Fact(DisplayName = "تعبئة سولار: قيد مدين سولار + عمولة / دائن المورد، وبمركز تكلفة الأتوبيس في البيان")]
    public async Task Fill_posts_diesel_and_commission_to_supplier()
    {
        var (fx, db, svc, owner, bus) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var result = await svc.AddAsync(owner, bus.Id, "2026-12-24", 100m, 1500m, 45m, 123456, "تعبئة اختبار", null, "PA-9001");
        Assert.True(result.Succeeded, result.Error);

        var fill = await db.FuelLogs.FirstAsync();
        Assert.Equal(100m, fill.Litres);
        Assert.Equal(1500m, fill.Cost);
        Assert.Equal(45m, fill.Commission);
        Assert.Equal("PA-9001", fill.ExternalRef);

        var entry = await db.JournalEntries.OrderByDescending(e => e.Id).FirstAsync();
        var lines = await db.JournalLines.Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == FuelFillService.DieselAccount && l.Debit == 1500m);
        Assert.Contains(lines, l => l.AccountCode == FuelFillService.CommissionAccount && l.Debit == 45m);
        Assert.Contains(lines, l => l.AccountCode == FuelFillService.SupplierAccount && l.Credit == 1545m);
        Assert.Contains("CC-7001", entry.Memo);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }

    [Fact(DisplayName = "تعبئة بلا عمولة: سطران فقط ويظل القيد متوازنًا")]
    public async Task Fill_without_commission_stays_balanced()
    {
        var (fx, db, svc, owner, bus) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var result = await svc.AddAsync(owner, bus.Id, "2026-12-24", 50m, 800m, 0m, null, null, null, null);
        Assert.True(result.Succeeded, result.Error);
        var entry = await db.JournalEntries.OrderByDescending(e => e.Id).FirstAsync();
        var lines = await db.JournalLines.Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Equal(2, lines.Count);
        Assert.DoesNotContain(lines, l => l.AccountCode == FuelFillService.CommissionAccount);
    }

    [Fact(DisplayName = "الحسابان 5080 و5090 يُنشآن مرة واحدة ولا يمسّان حسابًا قائمًا")]
    public async Task Accounts_are_created_once()
    {
        var (fx, db, svc, owner, bus) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        await svc.EnsureAccountsAsync();
        await svc.EnsureAccountsAsync();
        var diesel = await db.Accounts.Where(a => a.Code == "5080").ToListAsync();
        var comm = await db.Accounts.Where(a => a.Code == "5090").ToListAsync();
        Assert.Single(diesel);
        Assert.Single(comm);
        Assert.Equal("مصروف سولار الحافلات", diesel[0].Name);
        Assert.Equal("عمولات بتروآب", comm[0].Name);
    }
}
