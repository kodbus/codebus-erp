using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البند ١٦ من منظومة الصيانة (أمر المالك ٢٥–٢٨ ديسمبر): لكل صنف مدة ضمان بالأشهر،
/// وتُختم نهاية الضمان على سطر الصرف في التذكرة، ويجيب التقرير سؤالين:
/// ما زال تحت الضمان؟ وهل تكرر نفس الصنف على نفس الحافلة قبل انتهاء ضمان الصرف الأول؟
/// لا تُخترع بيانات: الصنف بلا ضمان (صفر) لا يظهر في أي منهما.
/// </summary>
public class PartWarrantyTests
{
    [Fact(DisplayName = "١٦: ختم الضمان عند الصرف + تقرير «تحت الضمان» + كشف التكرار داخل مدة الضمان")]
    public async Task Warranty_Stamped_Listed_And_Repeat_Detected()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 2, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "WR1", Name = "مكتب الضمان", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerWR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerWR", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "WR-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;

        var parts = new PartService(db, fx.Clock, audit);
        var part = (await parts.AddAsync(actor, "طرمبة ماء", "P-W1", 5, 900m, officeId: office.Id, warrantyMonths: 3)).Value!;
        var warranty = await parts.SetWarrantyAsync(actor, part.Id, 6);
        Assert.True(warranty.Succeeded, warranty.Error);

        var tickets = new MaintenanceTicketService(db, fx.Clock, audit);
        var t1 = (await tickets.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "ماء", Workshop = "ورشة النور" })).Value!;
        Assert.True((await tickets.AddPartAsync(actor, t1.Id, part.Id, 1)).Succeeded);

        // ١) ختم نهاية الضمان على سطر الصرف = تاريخ الصرف + ٦ أشهر
        var line = db.MaintenanceTicketParts.Single(x => x.TicketId == t1.Id);
        Assert.NotNull(line.WarrantyUntilUtc);
        var months = (line.WarrantyUntilUtc!.Value - line.AtUtc).TotalDays;
        Assert.InRange(months, 178, 186);   // نحو ٦ أشهر

        // ٢) يظهر في «تحت الضمان» مع أيام متبقية موجبة
        var svc = new PartWarrantyService(db, fx.Clock);
        var under = await svc.UnderWarrantyAsync(null);
        var row = Assert.Single(under);
        Assert.Equal("WR-1", row.BusNumber);
        Assert.Equal("طرمبة ماء", row.PartName);
        Assert.True(row.DaysLeft > 100);

        // ٣) إعادة صرف نفس الصنف على نفس الحافلة قبل انتهاء الضمان ← يُكشف كتكرار
        var t2 = (await tickets.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "ماء", Workshop = "ورشة الحرية" })).Value!;
        Assert.True((await tickets.AddPartAsync(actor, t2.Id, part.Id, 1)).Succeeded);
        var repeats = await svc.RepeatsAsync(null);
        var rep = Assert.Single(repeats);
        Assert.Equal("طرمبة ماء", rep.PartName);
        Assert.Equal(t1.Number, rep.FirstTicket);
        Assert.Equal(t2.Number, rep.RepeatTicket);

        // ٤) صنف بلا ضمان (صفر شهر) لا يظهر في أي من التقريرين
        var plain = (await parts.AddAsync(actor, "زيت فرامل", "P-W2", 10, 50m, officeId: office.Id)).Value!;
        var t3 = (await tickets.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "فرامل", Workshop = "ورشة النور" })).Value!;
        Assert.True((await tickets.AddPartAsync(actor, t3.Id, plain.Id, 1)).Succeeded);
        // سطرا الصرف لصنف الضمان فقط (لا يزيدان بقطعة بلا ضمان)، وتكرار واحد
        Assert.Equal(2, (await svc.UnderWarrantyAsync(null)).Count);
        Assert.Single(await svc.RepeatsAsync(null));
    }
}
