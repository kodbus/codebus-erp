using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٣ — الحوادث والتعويضات: مستند لكل حادث بأرقامه وطرفه المسؤول،
/// وترحيل قيمة الأضرار مصروفًا على خزينة مكتب المركبة مرة واحدة، ثم الإغلاق.
/// </summary>
public class AccidentTests
{
    [Fact(DisplayName = "الحوادث: تسجيل حادث، ترحيل الأضرار مرة واحدة، ثم الإغلاق")]
    public async Task Accident_Create_Post_Damage_Once_Then_Close()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "AC", Name = "مكتب الحوادث", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerAC", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerAC", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "AC-500", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق الحادث", Phone = "01000000777", OfficeId = office.Id })).Value!;

        var svc = new AccidentService(db, fx.Clock, audit);
        var created = await svc.CreateAsync(actor, new AccidentService.AccidentInput
        {
            BusId = bus.Id,
            DriverId = driver.Id,
            Date = Fmt.ToCairo(fx.Clock.UtcNow).ToString("yyyy-MM-dd"),
            Time = "08:30",
            Location = "طريق طهطا",
            Description = "اصطدام بالرصيف",
            OtherParty = "سيارة نقل 1234",
            PoliceReportNo = "PR-77",
            Fault = (int)AccidentFault.OurDriver,
            DamageCost = 1500m,
            CompensationDue = 0m
        });
        Assert.True(created.Succeeded, created.Error);
        var acc = created.Value!;
        Assert.StartsWith("AC-", acc.Number);
        Assert.Equal(AccidentStatus.Open, acc.Status);
        Assert.Equal(office.Id, acc.OfficeId);
        Assert.Null(acc.ExpenseId);

        // ترحيل الأضرار مصروفًا على مكتب المركبة
        var posted = await svc.PostDamageAsync(actor, acc.Id);
        Assert.True(posted.Succeeded, posted.Error);
        var exp = await db.Expenses.FirstAsync(e => e.Id == posted.Value!.ExpenseId);
        Assert.Equal(1500m, exp.Amount);
        Assert.Equal("صيانة", exp.Category);
        Assert.Equal(office.Id, exp.OfficeId);
        Assert.Equal(bus.Id, exp.BusId);

        // مرة واحدة فقط
        var again = await svc.PostDamageAsync(actor, acc.Id);
        Assert.False(again.Succeeded);
        Assert.Equal("already_posted", again.Code);

        // الإغلاق
        var closed = await svc.CloseAsync(actor, acc.Id, "انتهى المحضر");
        Assert.True(closed.Succeeded, closed.Error);
        Assert.Equal(AccidentStatus.Closed, closed.Value!.Status);
        Assert.False((await svc.CloseAsync(actor, acc.Id, null)).Succeeded);

        // القائمة تُرجع الحادث مغلقًا
        var list = await svc.ListAsync(actor);
        var row = Assert.Single(list);
        Assert.Equal(acc.Id, row.Id);
        Assert.Equal(AccidentStatus.Closed, row.Status);
    }
}
