using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل وحدة بتروآب: منع التكرار برقم الفاتورة · ربط اللوحة بالحافلة والتنبيه عند لوحة غير مربوطة ·
/// قيد مصروف متوازن لكل تفويلة · تنبيه تجاوز الاستهلاك · حساب لتر/١٠٠كم لكل حافلة.
/// </summary>
public class PetroAppImportTests
{
    private static PetroAppImportService.FillDto Fill(string inv, string plate, decimal litres, decimal cost, DateTime at, decimal? per100 = null)
        => new(inv, "codebus", plate, "2616", "TR-1", "سولار", 22.5m, litres, cost, null, per100, 0m, "كود باص 1", null, at);

    [Fact(DisplayName = "بتروآب: الاستيراد مرتين لا يُنشئ سطرين، والقيد متوازن لكل تفويلة")]
    public async Task Import_Is_Idempotent_And_Balanced()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx, "GFH-734");
        var svc = Make(db, fx);

        var at = fx.Clock.UtcNow;
        var first = await svc.ImportAsync(actor, new[] { Fill("11140794", "GFH-734", 157.3m, 3539.25m, at) });
        Assert.True(first.Succeeded, first.Error);
        Assert.Equal(1, first.Value!.New);
        Assert.Equal(0, first.Value.Unmapped);   // اللوحة مربوطة بحافلة عندنا
        Assert.Equal(bus.Id, (await db.PetroAppFills.AsNoTracking().FirstAsync()).BusId);

        var again = await svc.ImportAsync(actor, new[] { Fill("11140794", "GFH-734", 157.3m, 3539.25m, at) });
        Assert.True(again.Succeeded);
        Assert.Equal(0, again.Value!.New);
        Assert.Equal(1, again.Value.Duplicate);
        Assert.Single(await db.PetroAppFills.AsNoTracking().ToListAsync());

        // القيد متوازن ومسجَّل على حساب السولار ومركز تكلفة الحافلة
        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .OrderByDescending(e => e.Id).FirstAsync();
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        Assert.Equal(3539.25m, entry.Lines.Sum(l => l.Debit));
        Assert.Contains(entry.Lines, l => l.AccountCode == FuelFillService.DieselAccount && l.Debit == 3539.25m);
    }

    [Fact(DisplayName = "بتروآب: لوحة غير مربوطة تُحفظ موسومة ولا تُرحَّل بلا تنبيه")]
    public async Task Unmapped_Plate_Is_Flagged()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx, "GFH-734");
        var svc = Make(db, fx);

        var r = await svc.ImportAsync(actor, new[] { Fill("99990001", "XYZ-999", 100m, 2250m, fx.Clock.UtcNow) });
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(1, r.Value!.Unmapped);
        Assert.Contains("XYZ-999", r.Value.UnmappedPlates);
        var row = await db.PetroAppFills.AsNoTracking().FirstAsync();
        Assert.Null(row.BusId);
        Assert.Null(row.FuelLogId);
        var log = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Action == "استيراد تعبئات بتروآب");
        Assert.NotNull(log);
        Assert.Contains("XYZ-999", log!.Details);
    }

    [Fact(DisplayName = "بتروآب: تجاوز الاستهلاك يُعلَّم على الحافلة (٣٧ قياسي + ١٠٪)")]
    public async Task Consumption_Over_Limit_Flagged()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx, "GFH-734");
        var svc = Make(db, fx);
        var at = fx.Clock.UtcNow;
        await svc.ImportAsync(actor, new[]
        {
            Fill("A1", "GFH-734", 100m, 2250m, at, 45m),   // ٤٥ > ٣٧×١.١=٤٠.٧ ⇒ تجاوز
            Fill("A2", "GFH-734", 100m, 2250m, at, 30m)
        });
        var rows = await svc.ConsumptionAsync(at.AddDays(-1), at.AddDays(1));
        var row = Assert.Single(rows);
        Assert.Equal(37.5m, row.Per100);
        Assert.False(row.Over);   // المتوسط ٣٧.٥ داخل الحد

        Assert.True(PetroAppImportService.OverLimit(45m, 37m, 10m));
        Assert.False(PetroAppImportService.OverLimit(40m, 37m, 10m));
        Assert.False(PetroAppImportService.OverLimit(null, 37m, 10m));
    }

    [Fact(DisplayName = "بتروآب: تطبيع اللوحة يتجاهل الشُرَط والمسافات وحالة الحرف")]
    public void Plate_Normalization()
    {
        Assert.Equal("GFH734", PetroAppImportService.NormalizePlate("GFH-734"));
        Assert.Equal("GFH734", PetroAppImportService.NormalizePlate(" gfh 734 "));
        Assert.Equal(PetroAppImportService.NormalizePlate("GFY-481"), PetroAppImportService.NormalizePlate("gfy481"));
    }

    private static PetroAppImportService Make(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        var fuel = new FuelFillService(db, fx.Clock, audit, accounting);
        return new PetroAppImportService(db, fx.Clock, audit, fuel, new SettingsService(db));
    }

    private static async Task<(Actor actor, Office office, Bus bus)> SeedAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx, string plate)
    {
        var office = new Office { Code = "PA1", Name = "مكتب بتروآب", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerPA", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerPA", Role.Owner, "اختبار", office.Id);
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "PA-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        bus.PlateNumber = plate;
        await db.SaveChangesAsync();
        return (actor, office, bus);
    }
}
