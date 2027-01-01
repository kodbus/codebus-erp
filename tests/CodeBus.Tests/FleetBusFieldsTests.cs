using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر: «افحص كل شيء و بعد التأكد من عملها ثبت قواعدها» — نافذة الحافلة كلها مقفولة هنا.
/// عيب مقيس: عند إنشاء حافلة جديدة كانت أربع خانات تُهمَل بصمت (الطراز، تاريخ الرخصة، تاريخ التأمين، مزوّد التتبع)
/// لأن SaveBus يمرّرها إلى UpdateBusAsync فقط ولا يمرّرها في فرع الإنشاء.
/// </summary>
public class FleetBusFieldsTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, FleetService svc, Actor owner, Office office)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "مكتب الأسطول", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser
        {
            UserName = "owner1", FullName = "المالك", PasswordHash = "x",
            Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var svc = new FleetService(db, fx.Clock, audit);
        return (fx, db, svc, new Actor(user.Id, "owner1", Role.Owner, "اختبار", office.Id), office);
    }

    [Fact(DisplayName = "نافذة الحافلة (إنشاء): الخانات الأربع عشرة كلها تُحفظ — بما فيها الطراز وتاريخا الرخصة والتأمين ومزوّد التتبع")]
    public async Task Create_Persists_Every_Field_Of_The_Bus_Modal()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var created = await svc.CreateBusAsync(owner, new CreateBusRequest
        {
            Number = "باص-فحص-١",
            SeatCapacity = 33,
            BusType = "ميني باص",
            OfficeId = office.Id,
            OdometerKm = 123456,
            KmLastMaintenance = 120000,
            PlateNumber = "9876 ب ج",
            CostCenter = "CC-TEST",
            TrackingProviderId = "5550001",
            PetroappBusId = "9090",
            Model = "تيست-موديل",
            LicenceExpiry = "2027-11-30",
            InsuranceExpiry = "2028-03-15",
            TrackingProvider = "TESTGPS"
        });
        Assert.True(created.Succeeded, created.Error);

        var bus = await db.Buses.AsNoTracking().FirstAsync(b => b.Id == created.Value!.Id);
        Assert.Equal("باص-فحص-١", bus.Number);
        Assert.Equal(33, bus.SeatCapacity);
        Assert.Equal("ميني باص", bus.BusType);
        Assert.Equal(office.Id, bus.OfficeId);
        Assert.Equal(123456, bus.OdometerKm);
        Assert.Equal(120000, bus.KmLastMaintenance);
        Assert.Equal("9876 ب ج", bus.PlateNumber);
        Assert.Equal("CC-TEST", bus.CostCenter);
        Assert.Equal("5550001", bus.TrackingProviderId);
        Assert.Equal("9090", bus.PetroappBusId);
        // الأربع التي كانت تُهمَل بصمت:
        Assert.Equal("تيست-موديل", bus.Model);
        Assert.Equal(new DateTime(2027, 11, 30), bus.LicenceExpiry);
        Assert.Equal(new DateTime(2028, 3, 15), bus.InsuranceExpiry);
        Assert.Equal("TESTGPS", bus.TrackingProvider);
    }

    [Fact(DisplayName = "نافذة الحافلة (تعديل): تاريخ التأمين وحده يُحفظ ويُقرأ مرة ثانية، وتاريخ الرخصة لا يُمسّ")]
    public async Task Update_Saves_Insurance_Date_Alone()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var created = await svc.CreateBusAsync(owner, new CreateBusRequest
        {
            Number = "باص-فحص-٢", SeatCapacity = 49, BusType = "عادية", OfficeId = office.Id,
            LicenceExpiry = "2026-12-26"
        });
        Assert.True(created.Succeeded, created.Error);

        var updated = await svc.UpdateBusAsync(owner, created.Value!.Id, "باص-فحص-٢", 49, "عادية",
            model: null, licenceExpiry: "2026-12-26", insuranceExpiry: "2028-03-15");
        Assert.True(updated.Succeeded, updated.Error);

        var bus = await db.Buses.AsNoTracking().FirstAsync(b => b.Id == created.Value!.Id);
        Assert.Equal(new DateTime(2028, 3, 15), bus.InsuranceExpiry);
        Assert.Equal(new DateTime(2026, 12, 26), bus.LicenceExpiry);
    }

    [Fact(DisplayName = "تاريخ غير صحيح يُرفض برسالة، ولا يُكتب على الحافلة")]
    public async Task Invalid_Date_Is_Rejected()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var created = await svc.CreateBusAsync(owner, new CreateBusRequest
        {
            Number = "باص-فحص-٣", SeatCapacity = 49, BusType = "عادية", OfficeId = office.Id,
            LicenceExpiry = "26/12/2026"
        });
        Assert.False(created.Succeeded);
        Assert.Equal("invalid_date", created.Code);
        Assert.False(await db.Buses.AnyAsync(b => b.Number == "باص-فحص-٣"));
    }
}
