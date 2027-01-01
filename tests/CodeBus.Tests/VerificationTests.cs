using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الفكرة ٦ (أمر المالك ٢٧ ديسمبر): رقم تحقق قصير على التذكرة والبوليصة والفاتورة،
/// وشاشة تقول «صحيح» أو «غير صحيح» مع السبب. مقفول هنا.
/// </summary>
public class VerificationTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OFV", Name = "مكتب التحقق", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        return (fx, db);
    }

    [Fact(DisplayName = "رقم التحقق: ٦ خانات من أبجدية بلا 0/1/O/I، وثابت لنفس المستند، ومختلف لأي رقم آخر")]
    public void Code_Is_Six_Safe_Chars_And_Stable()
    {
        var a = VerificationService.Code("ticket", "T-1001");
        Assert.Equal(6, a.Length);
        Assert.DoesNotContain("0", a);
        Assert.DoesNotContain("1", a);
        Assert.DoesNotContain("O", a);
        Assert.DoesNotContain("I", a);
        Assert.Equal(a, VerificationService.Code("ticket", "T-1001"));
        Assert.NotEqual(a, VerificationService.Code("ticket", "T-1002"));
        Assert.NotEqual(a, VerificationService.Code("shipment", "T-1001"));
    }

    [Fact(DisplayName = "التحقق: بوليصة موجودة برقمها الصحيح ← صحيح؛ برقم تحقق خاطئ ← غير صحيح مع السبب")]
    public async Task Verify_Shipment_Right_And_Wrong()
    {
        var (fx, db) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var office = await db.Offices.FirstAsync();
        var user = new AppUser { UserName = "u1", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user); await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var svc = new ShipmentService(db, fx.Clock, audit);
        var actor = new Actor(user.Id, "u1", Role.BookingClerk, "اختبار", office.Id);
        var added = await svc.AddAsync(actor, "مرسل", "01000000001", "مستلم", "01000000002", 1, 50m, true, null, null, null);
        Assert.True(added.Succeeded, added.Error);
        var code = added.Value!.Code;

        var good = await VerificationService.VerifyAsync(db, code, VerificationService.Code("shipment", code));
        Assert.True(good.Ok, good.Reason);
        Assert.Equal("shipment", good.Kind);

        var bad = await VerificationService.VerifyAsync(db, code, "ZZZZZZ");
        Assert.False(bad.Ok);
        Assert.Contains("لا يطابق", bad.Reason);

        var missing = await VerificationService.VerifyAsync(db, "SHP-NOPE0000", "ZZZZZZ");
        Assert.False(missing.Ok);
        Assert.Contains("لا يوجد", missing.Reason);
    }

    [Fact(DisplayName = "التحقق: تذكرة موجودة ← صحيح، وتُقرأ بالحروف الصغيرة وبمسافات")]
    public async Task Verify_Ticket_Case_And_Spaces()
    {
        var (fx, db) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var office = await db.Offices.FirstAsync();
        var user = new AppUser { UserName = "u2", FullName = "موظف بيع", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user); await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "TR-V1", LineName = "خط اختبار", OriginCity = "الجيزة", DestinationCity = "أسيوط",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(2), BusNumber = "1",
            OfficeId = office.Id, CreatedByUserId = user.Id
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var t = new Ticket
        {
            TicketNumber = "T-777001", PassengerName = "راكب", Price = 40m, SeatNumber = 1,
            IssuedAtUtc = fx.Clock.UtcNow, Status = TicketStatus.Issued,
            TripId = trip.Id, OfficeId = office.Id, IssuedByUserId = user.Id
        };
        db.Tickets.Add(t); await db.SaveChangesAsync();

        var code = VerificationService.Code("ticket", "T-777001");
        var spaced = string.Join(" ", code.ToLowerInvariant().ToCharArray());
        var res = await VerificationService.VerifyAsync(db, "T-777001", spaced);
        Assert.True(res.Ok, res.Reason);
        Assert.Equal("ticket", res.Kind);
        Assert.Equal("سارية", res.Status);
    }
}
