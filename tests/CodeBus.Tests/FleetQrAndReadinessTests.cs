using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة د (أمر المالك ٢٨ ديسمبر): QR لكل حافلة يفتح كارت الحافلة نفسه،
/// تنبيه القطعة المتكررة يحسب ما صُرف عليها فعلًا، ولا تُصرف قطعة بلا تذكرة.
/// </summary>
public class FleetQrAndReadinessTests
{
    [Fact(DisplayName = "د: رابط QR يفتح كارت الحافلة، والصورة PNG صحيحة")]
    public void Qr_Url_And_Png()
    {
        var url = BusQrService.UrlFor("https://codebus.doasp.net/", 27);
        Assert.Equal("https://codebus.doasp.net/Fleet/BusCard/27", url);

        var png = BusQrService.Png(url);
        Assert.True(png.Length > 200);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4).ToArray());  // توقيع PNG
    }

    [Fact(DisplayName = "د: لا تُصرف قطعة بلا تذكرة صيانة")]
    public async Task Part_Cannot_Be_Issued_Without_Ticket()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 5, 30, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, _) = await SeedAsync(db, fx);
        var part = new Part { Name = "فلتر زيت", UnitPrice = 120m, Quantity = 10, MinQuantity = 2, OfficeId = office.Id, IsActive = true };
        db.Parts.Add(part);
        await db.SaveChangesAsync();

        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await svc.AddPartAsync(actor, 999999, part.Id, 2);
        Assert.False(r.Succeeded);
        Assert.Equal(10, (await db.Parts.AsNoTracking().FirstAsync(p => p.Id == part.Id)).Quantity);
    }

    [Fact(DisplayName = "د: القطعة المتكررة تحمل مجموع ما صُرف عليها")]
    public async Task Repeat_Reports_Spent()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 5, 30, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx);
        var part = new Part { Name = "طرمبة ماء", UnitPrice = 300m, Quantity = 10, MinQuantity = 1, OfficeId = office.Id, IsActive = true };
        db.Parts.Add(part);
        await db.SaveChangesAsync();

        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        // تذكرتان على نفس الحافلة، والقطعة نفسها تُصرف في كل منهما داخل الضمان
        var t1 = (await svc.ReportFromFieldAsync(actor, bus.Id, "تبريد", "تسريب ماء", "سائق", null)).Value!;
        Assert.True((await svc.AddPartAsync(actor, t1.Id, part.Id, 1)).Succeeded);
        var t2 = (await svc.ReportFromFieldAsync(actor, bus.Id, "تبريد", "تسريب ماء مرة أخرى", "سائق", null)).Value!;
        Assert.True((await svc.AddPartAsync(actor, t2.Id, part.Id, 2)).Succeeded);
        // ضمان شهر على الصنف ثم إعادة حساب تاريخ الانتهاء على السطور المصروفة
        await new PartService(db, fx.Clock, new AuditService(db, fx.Clock)).SetWarrantyAsync(actor, part.Id, 3);
        foreach (var line in await db.MaintenanceTicketParts.ToListAsync())
            line.WarrantyUntilUtc = line.AtUtc.AddMonths(3);
        await db.SaveChangesAsync();

        var repeats = await new PartWarrantyService(db, fx.Clock).RepeatsAsync(office.Id);
        var rep = Assert.Single(repeats);
        Assert.Equal("طرمبة ماء", rep.PartName);
        Assert.Equal(900m, rep.Spent);   // ٣ قطع × ٣٠٠
    }

    private static async Task<(Actor actor, Office office, Bus bus)> SeedAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var office = new Office { Code = "QR1", Name = "مكتب الرمز", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerQR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerQR", Role.Owner, "اختبار", office.Id);
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "QR-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        return (actor, office, bus);
    }
}
