using Microsoft.EntityFrameworkCore;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البنود ١–٣ من منظومة الصيانة (أمر المالك ٢٨ ديسمبر): جدول وقائي بالكيلومتر والزمن،
/// تنبيه مبكر ٥٠٠ كم أو ٧ أيام، ولوحة «ما يستحق هذا الأسبوع» مرتبة بالأولوية.
/// </summary>
public class PreventiveTests
{
    private static PreventivePlan Plan(int kmInterval, int daysInterval, int? lastKm, DateTime? lastAt)
        => new() { Id = 1, BusId = 1, ItemType = "زيت المحرك", KmInterval = kmInterval, DaysInterval = daysInterval, LastDoneKm = lastKm, LastDoneAtUtc = lastAt, IsActive = true };

    [Fact(DisplayName = "حساب الاستحقاق: سليم، قريب، متأخر بالكيلومتر والزمن")]
    public void Evaluate_States()
    {
        var now = new DateTime(2026, 12, 28, 1, 0, 0, DateTimeKind.Utc);
        // قطع ٤٠٠٠ من ١٠٠٠٠ → باقٍ ٦٠٠٠ = سليم
        var ok = PreventiveService.Evaluate(Plan(10000, 0, 1000, null), 5000, now);
        Assert.Equal(PreventiveService.State.Ok, ok.State);
        Assert.Equal(6000, ok.KmLeft);
        // قطع ٩٦٠٠ من ١٠٠٠٠ → باقٍ ٤٠٠ = قريب (حد التحذير ٥٠٠)
        Assert.Equal(PreventiveService.State.DueSoon, PreventiveService.Evaluate(Plan(10000, 0, 1000, null), 10600, now).State);
        // قطع ١٠٢٠٠ → متأخر
        Assert.Equal(PreventiveService.State.Overdue, PreventiveService.Evaluate(Plan(10000, 0, 1000, null), 11200, now).State);
        // زمني: آخر تنفيذ قبل ٨ أيام من دورة ٣٠ يومًا → قريب (باقٍ ٢٢؟ لا) — قبل ٢٤ يومًا → باقٍ ٦ = قريب
        Assert.Equal(PreventiveService.State.DueSoon, PreventiveService.Evaluate(Plan(0, 30, null, now.AddDays(-24)), 0, now).State);
        // قبل ٣١ يومًا → متأخر
        Assert.Equal(PreventiveService.State.Overdue, PreventiveService.Evaluate(Plan(0, 30, null, now.AddDays(-31)), 0, now).State);
        // بلا قراءة عداد لا يُعلَن متأخرًا
        Assert.Equal(PreventiveService.State.Ok, PreventiveService.Evaluate(Plan(10000, 0, 1000, null), null, now).State);
    }

    [Fact(DisplayName = "لوحة الأسبوع ترتّب المتأخر أولًا ثم الأقرب")]
    public async Task Due_This_Week_Orders_Overdue_First()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 1, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "PV1", Name = "مكتب الوقاية", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerPV", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerPV", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "PV-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;

        db.PreventivePlans.Add(new PreventivePlan { BusId = bus.Id, OfficeId = office.Id, ItemType = "زيت المحرك", KmInterval = 10000, DaysInterval = 0, LastDoneKm = 1000, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, CreatedBy = "ownerPV" });
        db.PreventivePlans.Add(new PreventivePlan { BusId = bus.Id, OfficeId = office.Id, ItemType = "فلتر هواء", KmInterval = 0, DaysInterval = 30, LastDoneAtUtc = fx.Clock.UtcNow.AddDays(-29), IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, CreatedBy = "ownerPV" });
        db.PreventivePlans.Add(new PreventivePlan { BusId = bus.Id, OfficeId = office.Id, ItemType = "سيور", KmInterval = 20000, DaysInterval = 0, LastDoneKm = 1000, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, CreatedBy = "ownerPV" });
        await db.SaveChangesAsync();
        // العداد يجعل الزيت متأخرًا (١٢٠٠٠ قطع من ١٠٠٠٠) والسيور سليمة
        var busRow = await db.Buses.FirstAsync(b => b.Id == bus.Id);
        busRow.OdometerKm = 12100;
        await db.SaveChangesAsync();

        var svc = new PreventiveService(db, fx.Clock, audit);
        var due = await svc.DueThisWeekAsync(actor);
        Assert.NotEmpty(due);
        Assert.Equal("زيت المحرك", due[0].ItemType);          // المتأخر أولًا
        Assert.Equal(PreventiveService.State.Overdue, due[0].State);
        Assert.DoesNotContain(due, d => d.ItemType == "سيور"); // السليم لا يظهر
        Assert.Contains(due, d => d.ItemType == "فلتر هواء");   // القريب يظهر

        // تسجيل التنفيذ يُعيد الحالة سليمة
        var plan = db.PreventivePlans.First(p => p.ItemType == "زيت المحرك");
        var done = await svc.MarkDoneAsync(actor, plan.Id, 12100);
        Assert.True(done.Succeeded, done.Error);
        var after = await svc.DueThisWeekAsync(actor);
        Assert.DoesNotContain(after, d => d.ItemType == "زيت المحرك");
    }
}
