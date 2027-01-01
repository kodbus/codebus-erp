using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل «ترحيل المتأخرة» (أمر main ٢٨ ديسمبر): تعبئات بتروآب المسجّلة بلا حافلة تُربط لوحاتها ثم تُرحّل بقيد متوازن،
/// وما لا حافلة له يبقى موسومًا ولا يُرحّل على مركز تكلفة مخترع. اللوحة عندنا «734» وبتروآب «GFH-734» ⇒ تُطابَق.
/// </summary>
public class PetroAppPostPendingTests
{
    [Fact(DisplayName = "ترحيل المتأخرة: يربط GFH-734 بحافلة 734 ويُرحّل بقيد متوازن، ويترك المجهولة موسومة")]
    public async Task PostPending_Maps_By_Plate_Digits_And_Posts_Balanced()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "PP", Name = "مكتب الترحيل", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPP", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        var bus = new Bus { Number = "734", PlateNumber = "734", SeatCapacity = 50, BusType = "مرسيدس", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();

        db.PetroAppFills.AddRange(
            new PetroAppFill
            {
                InvoiceNumber = "11140794", PlateNumber = "GFH-734", Litres = 157.3m, Cost = 3539.25m, ServiceFee = 32.28m,
                PricePerLitre = 22.5m, FuelType = "سولار", DriverName = "كود باص 1", AtUtc = fx.Clock.UtcNow, ImportedAtUtc = fx.Clock.UtcNow
            },
            new PetroAppFill
            {
                InvoiceNumber = "99990001", PlateNumber = "ZZZ-999", Litres = 80m, Cost = 1800m, ServiceFee = 15m,
                PricePerLitre = 22.5m, FuelType = "سولار", AtUtc = fx.Clock.UtcNow, ImportedAtUtc = fx.Clock.UtcNow
            });
        await db.SaveChangesAsync();

        var actor = new Actor(owner.Id, "ownerPP", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        var fuel = new FuelFillService(db, fx.Clock, audit, accounting);
        var svc = new PetroAppImportService(db, fx.Clock, audit, fuel, new SettingsService(db));

        var res = await svc.PostPendingAsync(actor);
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal(1, res.Value!.Mapped);        // GFH-734 ⇒ 734
        Assert.Equal(1, res.Value.Posted);
        Assert.Single(res.Value.StillUnmappedPlates);
        Assert.Contains("ZZZ-999", res.Value.StillUnmappedPlates);

        var mapped = await db.PetroAppFills.AsNoTracking().SingleAsync(f => f.InvoiceNumber == "11140794");
        Assert.Equal(bus.Id, mapped.BusId);
        Assert.NotNull(mapped.FuelLogId);

        var unmapped = await db.PetroAppFills.AsNoTracking().SingleAsync(f => f.InvoiceNumber == "99990001");
        Assert.Null(unmapped.BusId);
        Assert.Null(unmapped.FuelLogId);

        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).OrderByDescending(e => e.Id).FirstAsync();
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        Assert.Equal(32.28m, entry.Lines.Single(l => l.AccountCode == FuelFillService.CommissionAccount).Debit);
        Assert.Equal(3539.25m + 32.28m, entry.Lines.Single(l => l.AccountCode == FuelFillService.SupplierAccount).Credit);

        // الترحيل مرة ثانية لا يُنشئ قيدًا آخر (الصف له قيد بالفعل)
        var again = await svc.PostPendingAsync(actor);
        Assert.True(again.Succeeded);
        Assert.Equal(0, again.Value!.Posted);
    }
}
