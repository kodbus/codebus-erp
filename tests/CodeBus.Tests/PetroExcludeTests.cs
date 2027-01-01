using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل استبعاد تعبئة بتروآب (أمر المالك ٢٩ ديسمبر): المستبعدة تبقى في السجل ولا تُحذف،
/// وتخرج من عدّاد «غير مربوطة» ومن حساب وقود الحافلات والتقارير، والتراجع يعيدها.
/// </summary>
public class PetroExcludeTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor owner, Bus bus, PetroAppImportService svc)>
        SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "EX", Name = "مكتب استبعاد", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "EX-1", PlateNumber = "GFH-734", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus);
        var user = new AppUser { UserName = "ownerEX", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var owner = new Actor(user.Id, user.UserName, Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fuel = new FuelFillService(db, fx.Clock, audit, new AccountingService(db, fx.Clock, audit, new SettingsService(db)));
        var svc = new PetroAppImportService(db, fx.Clock, audit, fuel, new SettingsService(db));
        return (fx, db, owner, bus, svc);
    }

    [Fact(DisplayName = "استبعاد تعبئة: تخرج من العدّاد ومن حساب الوقود، وتبقى في السجل، والتراجع يعيدها")]
    public async Task Exclude_RemovesFromCounterAndConsumption_KeepsRow()
    {
        var (fx, db, owner, bus, svc) = await SetupAsync();
        await using var _fx = fx;
        db.PetroAppFills.Add(new PetroAppFill
        {
            InvoiceNumber = "7001", PlateNumber = "RNA-272", Litres = 177.79m, Cost = 4000.28m,
            AtUtc = new DateTime(2026, 12, 29, 0, 12, 0, DateTimeKind.Utc), ImportedAtUtc = fx.Clock.UtcNow, ImportedBy = "test",
            BusId = bus.Id, OfficeId = bus.OfficeId
        });
        await db.SaveChangesAsync();

        var from = new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        Assert.Single(await svc.ConsumptionAsync(from, to));                 // قبل الاستبعاد: داخل حساب الوقود

        var r = await svc.ExcludeAsync(owner, "7001", "ليست تبع كود باص");
        Assert.True(r.Succeeded, r.Error);

        Assert.Empty(await svc.ConsumptionAsync(from, to));                  // بعد الاستبعاد: خارج الحساب
        var row = await db.PetroAppFills.AsNoTracking().FirstAsync(f => f.InvoiceNumber == "7001");
        Assert.NotNull(row);                                                  // الصف باقٍ — لم يُحذف
        Assert.True(row.IsExcluded);
        Assert.Equal(4000.28m, row.Cost);                                     // المبلغ لم يُمسّ
        Assert.Equal(0, await db.PetroAppFills.CountAsync(f => f.BusId == null && f.ExcludedAtUtc == null)); // العدّاد لا يعدّها
        Assert.Single(await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("غير منسوبة")).ToListAsync());
        // المال يبقى مصروفًا في دفاتر الشركة: قيد 5080 بلا مركز تكلفة حافلة
        var je = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstAsync(e => e.Memo.Contains("غير منسوبة"));
        Assert.Equal(4000.28m, je.Lines.Single(l => l.AccountCode == "5080").Debit);
        Assert.Null(je.CostCenter);

        var back = await svc.UnexcludeAsync(owner, "7001");
        Assert.True(back.Succeeded, back.Error);
        Assert.Single(await svc.ConsumptionAsync(from, to));                  // عادت للحساب
    }

    [Fact(DisplayName = "التراجع عن «غير منسوبة» يعكس قيدها فعليًا (قفل عيب ٢٩ ديسمبر)")]
    public async Task Unexclude_ReversesUnassignedEntry()
    {
        var (fx, db, owner, bus, svc) = await SetupAsync();
        await using var _fx = fx;
        db.PetroAppFills.Add(new PetroAppFill
        {
            InvoiceNumber = "7003", PlateNumber = "RNA-272", Litres = 177.79m, Cost = 4000.28m, ServiceFee = 36.48m,
            AtUtc = new DateTime(2026, 12, 29, 0, 12, 0, DateTimeKind.Utc), ImportedAtUtc = fx.Clock.UtcNow, ImportedBy = "test",
            BusId = bus.Id, OfficeId = bus.OfficeId
        });
        await db.SaveChangesAsync();

        Assert.True((await svc.ExcludeAsync(owner, "7003", "غير منسوبة")).Succeeded);
        var unassigned = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstAsync(e => e.Memo.Contains("غير منسوبة"));
        var before = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync();
        var fuelCreditBefore = before.SelectMany(e => e.Lines).Where(l => l.AccountCode == "5080").Sum(l => l.Credit);

        Assert.True((await svc.UnexcludeAsync(owner, "7003")).Succeeded);

        var after = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync();
        Assert.Contains(after, e => e.Reference == "JE-FIX-" + unassigned.Reference);   // عُكس فعلًا
        var fuelCreditAfter = after.SelectMany(e => e.Lines).Where(l => l.AccountCode == "5080").Sum(l => l.Credit);
        Assert.Equal(fuelCreditBefore + 4000.28m, fuelCreditAfter);                      // 5080 رجع بالعكس
        Assert.All(after, e => Assert.Equal(e.Lines.Sum(l => l.Debit), e.Lines.Sum(l => l.Credit)));
    }

    [Fact(DisplayName = "لا استبعاد لتعبئة مرحَّلة بقيد")]
    public async Task Exclude_RefusesPostedFill()
    {
        var (fx, db, owner, bus, svc) = await SetupAsync();
        await using var _fx = fx;
        db.PetroAppFills.Add(new PetroAppFill
        {
            InvoiceNumber = "7002", Litres = 100m, Cost = 2250m, AtUtc = fx.Clock.UtcNow,
            ImportedAtUtc = fx.Clock.UtcNow, ImportedBy = "test", BusId = bus.Id, OfficeId = bus.OfficeId, FuelLogId = 999
        });
        await db.SaveChangesAsync();
        var r = await svc.ExcludeAsync(owner, "7002", "اختبار");
        Assert.False(r.Succeeded);
        Assert.Equal("posted", r.Code);
    }
}
