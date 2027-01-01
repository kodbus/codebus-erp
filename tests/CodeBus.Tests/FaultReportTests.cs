using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البندين ٩–١٠ (أمر المالك ٢٨ ديسمبر): بلاغ عطل من الميدان بزر واحد يُفتح به أمر شغل بلا صلاحية إدارة،
/// وتنبيه «استبدل لا تصلح» عند تكرار العطل نفسه ثلاث مرات على الحافلة نفسها.
/// </summary>
public class FaultReportTests
{
    [Fact(DisplayName = "بلاغ الميدان يفتح أمر شغل، وتكرار العطل ثلاثًا يُنذر بالاستبدال")]
    public async Task Field_Report_And_Repeat_Alert()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 1, 30, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "FR1", Name = "مكتب البلاغات", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerFR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var sup = new AppUser { UserName = "supFR", FullName = "مشرف", PasswordHash = "x", Role = Role.Supervisor, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(owner, sup);
        await db.SaveChangesAsync();
        var ownerActor = new Actor(owner.Id, "ownerFR", Role.Owner, "اختبار", office.Id);
        var supActor = new Actor(sup.Id, "supFR", Role.Supervisor, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(ownerActor, new CreateBusRequest { Number = "FR-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var svc = new MaintenanceTicketService(db, fx.Clock, audit);

        // المشرف يبلّغ بلا صلاحية إدارة الأسطول
        var r1 = await svc.ReportFromFieldAsync(supActor, bus.Id, "فرامل", "صوت في الفرامل عند التوقف", "أحمد السائق", "fault-x.jpg");
        Assert.True(r1.Succeeded, r1.Error);
        Assert.Equal("أحمد السائق", r1.Value!.ReportedByName);
        Assert.Equal("fault-x.jpg", r1.Value.ReportMediaPath);

        // بلاغ بلا وصف كافٍ يُرفض
        var bad = await svc.ReportFromFieldAsync(supActor, bus.Id, "فرامل", "خرب", null, null);
        Assert.False(bad.Succeeded);

        // عطل ثالث من النوع نفسه → تنبيه «استبدل لا تصلح»
        await svc.ReportFromFieldAsync(supActor, bus.Id, "فرامل", "الفرامل تفشل مرة أخرى", "سائق آخر", null);
        await svc.ReportFromFieldAsync(supActor, bus.Id, "فرامل", "نفس العطل يتكرر", "سائق ثالث", null);
        var repeats = await svc.RepeatFaultsAsync(ownerActor);
        Assert.Contains(repeats, r => r.BusNumber == "FR-1" && r.FaultType == "فرامل" && r.Count >= 3 && r.Advice.Contains("فحصًا لا إصلاحًا"));

        // عطل مختلف لا يُحسب تكرارًا
        var other = await svc.ReportFromFieldAsync(supActor, bus.Id, "تكييف", "التكييف لا يبرد", "سائق", null);
        Assert.True(other.Succeeded);
        var repeats2 = await svc.RepeatFaultsAsync(ownerActor);
        Assert.DoesNotContain(repeats2, r => r.FaultType == "تكييف");
    }

    [Fact(DisplayName = "العطل المتكرر: ثلاث مرات في ٣٠ يومًا تُنبّه، وثلاث مرات متباعدة لا تُنبّه، والتواريخ تُذكر")]
    public async Task Repeat_Fault_Thirty_Day_Window_With_Dates()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "RF1", Name = "مكتب التكرار", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerRF", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerRF", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "RF-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var svc = new MaintenanceTicketService(db, fx.Clock, audit);

        // ثلاث تذاكر لنفس العطل داخل ٣٠ يومًا
        for (var i = 0; i < 3; i++)
        {
            db.MaintenanceTickets.Add(new MaintenanceTicket
            {
                BusId = bus.Id, OfficeId = office.Id, Number = "RF-" + (i + 1), FaultType = "فرامل",
                Status = MaintenanceTicketStatus.Closed, OpenedAtUtc = fx.Clock.UtcNow.AddDays(-i * 5),
                ClosedAtUtc = fx.Clock.UtcNow.AddDays(-i * 5).AddHours(2)
            });
        }
        await db.SaveChangesAsync();

        var repeats = await svc.RepeatFaultsAsync(actor, 30, 3);
        var hit = Assert.Single(repeats);
        Assert.Equal(3, hit.Count);
        Assert.Equal("فرامل", hit.FaultType);
        Assert.NotNull(hit.Dates);
        Assert.Equal(3, hit.Dates!.Count);

        // النافذة الضيقة (٧ أيام) لا ترى إلا تذكرتين ⇒ لا تنبيه
        var narrow = await svc.RepeatFaultsAsync(actor, 7, 3);
        Assert.Empty(narrow);
    }
}
