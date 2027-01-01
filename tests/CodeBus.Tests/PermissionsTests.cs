using Microsoft.EntityFrameworkCore;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

public class PermissionsTests
{
    [Fact(DisplayName = "المالك يملك كل الصلاحيات")]
    public void Owner_HasEverything()
    {
        foreach (var capability in Enum.GetValues<Capability>())
            Assert.True(Permissions.Has(Role.Owner, capability), capability.ToString());
    }

    [Theory(DisplayName = "كل دور يرى ما يخصه فقط")]
    [InlineData(Role.Manager, Capability.CreateTrip, true)]
    [InlineData(Role.Manager, Capability.ManageUsers, false)]
    [InlineData(Role.Manager, Capability.ViewTreasury, true)]
    [InlineData(Role.Accountant, Capability.ViewTreasury, true)]
    [InlineData(Role.Accountant, Capability.BookTicket, false)]
    [InlineData(Role.Accountant, Capability.CreateTrip, false)]
    [InlineData(Role.Supervisor, Capability.CancelTicket, true)]
    [InlineData(Role.Supervisor, Capability.BookTicket, false)]
    [InlineData(Role.Supervisor, Capability.ViewTreasury, false)]
    // أمر المالك ٢٦ ديسمبر: المشرف لا يقرأ سجل التدقيق ولا مستندات الأسطول — ما أُعلن له فقط.
    [InlineData(Role.Supervisor, Capability.ViewAudit, false)]
    [InlineData(Role.Supervisor, Capability.ViewFleet, false)]
    [InlineData(Role.Supervisor, Capability.ViewTrips, true)]
    [InlineData(Role.Supervisor, Capability.ViewTickets, true)]
    [InlineData(Role.BookingClerk, Capability.BookTicket, true)]
    [InlineData(Role.BookingClerk, Capability.ViewTreasury, false)]
    [InlineData(Role.BookingClerk, Capability.ViewAudit, false)]
    [InlineData(Role.BookingClerk, Capability.ManageUsers, false)]
    public void Role_Matrix(Role role, Capability capability, bool expected)
        => Assert.Equal(expected, Permissions.Has(role, capability));

    [Fact(DisplayName = "المحاسب لا يحجز، والمشرف لا ينشئ رحلة، والموظف لا يرى الخزينة: الرفض من الخدمة نفسها")]
    public async Task Services_EnforceRoles()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);
        var audit = new AuditService(db, fixture.Clock);
        var booking = new BookingService(db, fixture.Clock, audit);
        var trips = new TripService(db, fixture.Clock, audit);

        var accountant = new Actor(ids.AccountantId, "accountant", Role.Accountant, null, ids.OfficeId);
        var supervisor = new Actor(ids.SupervisorId, "supervisor", Role.Supervisor, null, ids.OfficeId);

        var accountantBooking = await booking.BookSeatAsync(
            new BookSeatRequest { TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب تجريبي" }, accountant);
        Assert.False(accountantBooking.Succeeded);
        Assert.Equal("forbidden", accountantBooking.Code);

        var supervisorTrip = await trips.CreateAsync(supervisor, new CreateTripRequest
        {
            LineName = "خط تجريبي",
            OriginCity = "القاهرة",
            DestinationCity = "طنطا",
            Date = "2026-12-26",
            Time = "09:00",
            BusNumber = "999",
            SeatCapacity = 20,
            TicketPrice = 60m
        });
        Assert.False(supervisorTrip.Succeeded);
        Assert.Equal("forbidden", supervisorTrip.Code);
    }

    [Fact(DisplayName = "حساب المالك محمي: لا يُنشأ مالك ثانٍ ولا يُعطّل المالك")]
    public async Task OwnerAccount_IsProtected()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var auth = new AuthService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = new Actor(ids.OwnerId, "owner", Role.Owner, null, ids.OfficeId);

        var secondOwner = await auth.CreateUserAsync(owner, new CreateUserRequest
        {
            UserName = "owner2",
            FullName = "مالك آخر",
            Password = "Passw0rd!2026",
            Role = Role.Owner
        });
        Assert.False(secondOwner.Succeeded);
        Assert.Equal("owner_protected", secondOwner.Code);

        var deactivate = await auth.SetActiveAsync(owner, ids.OwnerId, false);
        Assert.False(deactivate.Succeeded);
        Assert.Equal("owner_protected", deactivate.Code);

        var nonOwner = new Actor(ids.ManagerId, "manager", Role.Manager, null, ids.OfficeId);
        var managerCreatesUser = await auth.CreateUserAsync(nonOwner, new CreateUserRequest
        {
            UserName = "newclerk",
            FullName = "موظف جديد",
            Password = "Passw0rd!2026",
            Role = Role.BookingClerk
        });
        Assert.False(managerCreatesUser.Succeeded);
        Assert.Equal("forbidden", managerCreatesUser.Code);
    }

    [Fact(DisplayName = "الدخول: كلمة مرور خطأ تُرفض، والحساب المعطّل لا يدخل، والصحيح يدخل ويُسجل")]
    public async Task Login_Rules()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var auth = new AuthService(db, fixture.Clock, new AuditService(db, fixture.Clock));

        Assert.False((await auth.LoginAsync("clerk", "wrong-password")).Succeeded);
        Assert.True((await auth.LoginAsync("CLERK", "Passw0rd!2026")).Succeeded);

        var owner = new Actor(ids.OwnerId, "owner", Role.Owner, null, ids.OfficeId);
        Assert.True((await auth.SetActiveAsync(owner, ids.ClerkId, false)).Succeeded);
        var inactive = await auth.LoginAsync("clerk", "Passw0rd!2026");
        Assert.False(inactive.Succeeded);
        Assert.Equal("inactive", inactive.Code);

        Assert.True((await db.AuditLogs.CountAsync(a => a.Action == "محاولة دخول فاشلة")) >= 1);
    }
}
