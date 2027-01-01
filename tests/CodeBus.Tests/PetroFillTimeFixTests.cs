using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل تصحيح وقت تعبئة بتروآب (أمر المالك ٢٩ ديسمبر): الوقت وحده يتغيّر،
/// وإن تغيّر اليوم يُعكس القيد القديم ويُبطَل مستنده ويُعاد الترحيل على التاريخ الصحيح.
/// </summary>
public class PetroFillTimeFixTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor owner, Bus bus, FuelFillService fuel, PetroFillTimeFixService fix)>
        SetupAsync(DateTime now)
    {
        var fx = new TestDb(now);
        var db = await fx.CreateAsync();
        var office = new Office { Code = "TF", Name = "مكتب تصحيح الوقت", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "TF-1", PlateNumber = "GFH-734", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus);
        var user = new AppUser { UserName = "ownerTF", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var owner = new Actor(user.Id, user.UserName, Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        var fuel = new FuelFillService(db, fx.Clock, audit, accounting);
        var fix = new PetroFillTimeFixService(db, fx.Clock, audit, accounting, fuel);
        return (fx, db, owner, bus, fuel, fix);
    }

    [Fact(DisplayName = "تصحيح وقت تعبئة غير مرحَّلة: الوقت يتغيّر ويُكتب سطر تدقيق")]
    public async Task Fix_Unposted_ChangesTimeAndAudits()
    {
        var (fx, db, owner, _, _, fix) = await SetupAsync(new DateTime(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        // المخزَّن خطأً: ٢٩/١٢ ٠١:٠٧ القاهرة (= ٢٨/١٢ ٢٣:٠٧Z)
        var fill = new PetroAppFill
        {
            InvoiceNumber = "9001", PlateNumber = "RNA-261", Litres = 300m, Cost = 6750m,
            AtUtc = new DateTime(2026, 12, 28, 23, 7, 0, DateTimeKind.Utc), ImportedAtUtc = fx.Clock.UtcNow, ImportedBy = "test"
        };
        db.PetroAppFills.Add(fill);
        await db.SaveChangesAsync();

        var r = await fix.FixAsync(owner, "9001", new DateTime(2026, 12, 28, 23, 7, 0), "تصحيح توقيت بتروآب");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("28/12/2026 23:07", r.Value!.NewCairo);
        Assert.True(r.Value.DayChanged);   // من ٢٩/١٢ ٠١:٠٧ إلى ٢٨/١٢ ٢٣:٠٧ — اليوم تغيّر لكن بلا قيد فلا أثر محاسبي

        var after = await db.PetroAppFills.AsNoTracking().FirstAsync(f => f.InvoiceNumber == "9001");
        Assert.Equal(new DateTime(2026, 12, 28, 21, 7, 0, DateTimeKind.Utc), after.AtUtc);
        Assert.Equal(6750m, after.Cost);              // المبلغ لم يُمسّ
        Assert.Equal("RNA-261", after.PlateNumber);   // اللوحة لم تُمسّ
        var audit = await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("تصحيح وقت تعبئة")).ToListAsync();
        Assert.Single(audit);
    }

    [Fact(DisplayName = "تصحيح وقت تعبئة مرحَّلة: قيد عكسي + إبطال المستند + ترحيل على التاريخ الصحيح والميزان متوازن")]
    public async Task Fix_Posted_DayChange_ReversesAndReposts()
    {
        var (fx, db, owner, bus, fuel, fix) = await SetupAsync(new DateTime(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        // تعبئة مرحَّلة بتاريخ ٢٩/١٢ (خطأ) — الصحيح ٢٨/١٢ ٢٣:٠٧
        var added = await fuel.AddAsync(owner, bus.Id, "2026-12-29", 300m, 6750m, 61.56m, null, "بتروآب — فاتورة 9002", null, "9002");
        Assert.True(added.Succeeded, added.Error);
        var fill = new PetroAppFill
        {
            InvoiceNumber = "9002", PlateNumber = "RNA-261", Litres = 300m, Cost = 6750m, ServiceFee = 61.56m,
            AtUtc = new DateTime(2026, 12, 29, 1, 7, 0, DateTimeKind.Utc), ImportedAtUtc = fx.Clock.UtcNow, ImportedBy = "test",
            BusId = bus.Id, OfficeId = bus.OfficeId, FuelLogId = added.Value!.Id
        };
        db.PetroAppFills.Add(fill);
        await db.SaveChangesAsync();

        var r = await fix.FixAsync(owner, "9002", new DateTime(2026, 12, 28, 23, 7, 0), "تصحيح توقيت بتروآب");
        Assert.True(r.Succeeded, r.Error);
        Assert.True(r.Value!.DayChanged);
        Assert.StartsWith("JE-FIX-", r.Value.ReversalRef);
        Assert.True(r.Value.Balanced);

        var oldFuel = await db.FuelLogs.AsNoTracking().FirstAsync(f => f.Id == added.Value!.Id);
        Assert.NotNull(oldFuel.VoidedAtUtc);                       // إبطال لا حذف
        var newFuel = await db.FuelLogs.AsNoTracking().FirstAsync(f => f.Id == r.Value.NewFuelLogId);
        Assert.Null(newFuel.VoidedAtUtc);
        Assert.Equal(new DateTime(2026, 12, 28), newFuel.Date);     // التاريخ الصحيح
        Assert.Equal(6750m, newFuel.Cost);

        var after = await db.PetroAppFills.AsNoTracking().FirstAsync(f => f.InvoiceNumber == "9002");
        Assert.Equal(new DateTime(2026, 12, 28, 21, 7, 0, DateTimeKind.Utc), after.AtUtc);
        Assert.Equal(r.Value.NewFuelLogId, after.FuelLogId);

        var entries = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync();
        Assert.Contains(entries, e => e.Reference.StartsWith("JE-FIX-"));
        Assert.All(entries, e => Assert.Equal(e.Lines.Sum(l => l.Debit), e.Lines.Sum(l => l.Credit)));
    }

    [Fact(DisplayName = "وقت بغير توقيت القاهرة (UTC) يُرفض ولا يمسّ شيئًا")]
    public async Task Fix_RejectsUtcInput()
    {
        var (fx, db, owner, _, _, fix) = await SetupAsync(new DateTime(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        db.PetroAppFills.Add(new PetroAppFill { InvoiceNumber = "9003", Litres = 10m, Cost = 225m, AtUtc = fx.Clock.UtcNow, ImportedAtUtc = fx.Clock.UtcNow, ImportedBy = "test" });
        await db.SaveChangesAsync();
        var r = await fix.FixAsync(owner, "9003", new DateTime(2026, 12, 28, 21, 7, 0, DateTimeKind.Utc), "خطأ");
        Assert.False(r.Succeeded);
        Assert.Equal("not_cairo", r.Code);
    }

    [Fact(DisplayName = "تصحيح الوقت لغير المالك مرفوض")]
    public async Task Fix_RejectsNonOwner()
    {
        var (fx, db, _, _, _, fix) = await SetupAsync(new DateTime(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        db.PetroAppFills.Add(new PetroAppFill { InvoiceNumber = "9004", Litres = 10m, Cost = 225m, AtUtc = fx.Clock.UtcNow, ImportedAtUtc = fx.Clock.UtcNow, ImportedBy = "test" });
        await db.SaveChangesAsync();
        var clerk = new Actor(99, "clerk", Role.BookingClerk, "اختبار");
        var r = await fix.FixAsync(clerk, "9004", new DateTime(2026, 12, 28, 21, 7, 0), "محاولة");
        Assert.False(r.Succeeded);
        Assert.Equal("forbidden", r.Code);
    }
}
