using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل قراءة العدّاد (أمر main ٢٨ ديسمبر): ملف بتروآب إن حمل قراءة عدّاد تُخزَّن،
/// ويُحسب لتر/١٠٠كم من المسافة بينها وبين التعبئة السابقة لنفس الحافلة.
/// وبلا قراءة عدّاد لا يُكتب «داخل الحد» بل «غير محسوب» — لا ادّعاء بلا رقم.
/// </summary>
public class PetroAppOdometerTests
{
    private const string Json = """
    {"bills":[
      {"billNumber":"90000001","plate":"GFH-734","liters":200,"cost":4500,"date":"2026-12-20","odometer":100000},
      {"billNumber":"90000002","plate":"GFH-734","liters":231.13,"cost":5200.40,"date":"2026-12-28","odometer":100500},
      {"billNumber":"90000003","plate":"GFY-481","liters":150,"cost":3375,"date":"2026-12-28"}
    ]}
    """;

    [Fact(DisplayName = "قراءة العدّاد تُخزَّن، ولتر/١٠٠كم يُحسب من المسافة بين تعبئتين")]
    public async Task Odometer_Is_Stored_And_Consumption_Is_Computed()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "OD", Name = "مكتب العدّاد", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerOD", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        db.Buses.Add(new Bus { Number = "OD-734", PlateNumber = "GFH-734", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        db.Buses.Add(new Bus { Number = "OD-481", PlateNumber = "GFY-481", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        var fuel = new FuelFillService(db, fx.Clock, audit, accounting);
        var svc = new PetroAppImportService(db, fx.Clock, audit, fuel, new SettingsService(db));
        var actor = new Actor(owner.Id, "ownerOD", Role.Owner, "اختبار");

        var parsed = PetroAppFileImport.Parse(Json, fx.Clock.UtcNow);
        Assert.Equal(3, parsed.Fills.Count);
        Assert.Equal(100000m, parsed.Fills[0].OdometerKm);     // العدّاد يُقرأ من الملف

        var res = await svc.ImportAsync(actor, parsed.Fills);
        Assert.True(res.Succeeded, res.Error);

        var rows = await db.PetroAppFills.AsNoTracking().OrderBy(f => f.AtUtc).ToListAsync();
        Assert.Equal(100000, rows[0].OdometerKm);
        Assert.Equal(100500, rows[1].OdometerKm);
        Assert.Null(rows[0].ConsumptionPer100);                 // أول تعبئة: لا مسافة قبلها
        Assert.Equal(decimal.Round(231.13m * 100m / 500m, 1), rows[1].ConsumptionPer100); // 46.2
        Assert.Null(rows[2].OdometerKm);                        // بلا عدّاد
        Assert.Null(rows[2].ConsumptionPer100);                 // فلا حساب
    }

    [Fact(DisplayName = "وسم الاستهلاك: «غير محسوب» بلا رقم، ولا «داخل الحد» إلا بحساب فعلي")]
    public void Consumption_Status_Never_Claims_Without_A_Number()
    {
        Assert.Equal("غير محسوب", PetroAppImportService.ConsumptionStatus(null, 37m, 10m));
        Assert.Equal("غير محسوب", PetroAppImportService.ConsumptionStatus(0m, 37m, 10m));
        Assert.Equal("داخل الحد", PetroAppImportService.ConsumptionStatus(38m, 37m, 10m));
        Assert.Equal("تجاوز الحد", PetroAppImportService.ConsumptionStatus(41m, 37m, 10m));
    }
}
