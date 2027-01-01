using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>وكلاء الحجز بالعمولة: نسبة التذاكر، تسوية بعدد × عمولة ثابتة، اعتماد وصرف بقيد على 5060.</summary>
public class AgentTests
{
    [Fact(DisplayName = "الوكلاء: تُنسب التذاكر، والتسوية = العدد × العمولة، وتُصرف مرة واحدة بقيد 5060")]
    public async Task Agent_Attribute_Settle_Approve()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = now };
        db.Users.AddRange(owner, clerk);
        db.Buses.Add(new Bus { Number = "2616", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();
        var bus = db.Buses.First();
        var trip = new Trip { Code = "T1", LineName = "سوهاج — رمسيس", OriginCity = "سوهاج", DestinationCity = "رمسيس",
            DepartureAtUtc = now.AddHours(2), BusNumber = bus.Number, SeatCapacity = 50, TicketPrice = 370m,
            Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = now, CreatedByUserId = owner.Id };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var agents = new AgentService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var a = await agents.SaveAsync(actor, 0, "وكيل سوهاج", "01000000000", 15m, office.Id, null);
        Assert.True(a.Succeeded, a.Error);
        Assert.Single(await agents.ListAsync());
        Assert.False((await agents.SaveAsync(actor, 0, "x", null, 0m, null, null)).Succeeded);

        // تذكرتان ساريتان + ملغاة
        for (var i = 0; i < 3; i++)
        {
            db.Tickets.Add(new Ticket { TicketNumber = $"TK{i}", TripId = trip.Id, SeatNumber = i + 1, PassengerName = $"راكب {i}",
                Price = 370m, PaidCash = 370m, OfficeId = office.Id, IssuedAtUtc = now, IssuedByUserId = clerk.Id, Status = i == 2 ? TicketStatus.Cancelled : TicketStatus.Issued });
        }
        await db.SaveChangesAsync();

        var un = await agents.UnattributedAsync(null, null);
        Assert.Equal(2, un.Count);                            // الملغاة لا تُنسب

        var ids = db.Tickets.Where(t => t.Status == TicketStatus.Issued).Select(t => t.Id).ToList();
        var att = await agents.AttributeAsync(actor, a.Value!.Id, ids);
        Assert.True(att.Succeeded, att.Error);
        Assert.Equal(2, att.Value);
        Assert.Empty(await agents.UnattributedAsync(null, null));

        var prev = await agents.PreviewAsync(a.Value.Id, null, null);
        Assert.Equal(2, prev.Count);
        Assert.Equal(15m, prev.PerTicket);
        Assert.Equal(30m, prev.Total);

        var s = await agents.SettleAsync(actor, a.Value.Id, null, null, null);
        Assert.True(s.Succeeded, s.Error);
        Assert.Equal(30m, s.Value!.TotalCommission);
        Assert.False((await agents.SettleAsync(actor, a.Value.Id, null, null, null)).Succeeded);   // تقاطع

        Assert.True((await agents.ApproveAsync(actor, s.Value.Id, paidNow: true)).Succeeded);
        var mv = db.TreasuryTransactions.Single(t => t.Category == "عمولة وكلاء");
        Assert.Equal(30m, mv.Amount);
        Assert.Equal(LedgerDirection.Out, mv.Direction);
        Assert.Contains(db.JournalEntries.Where(j => j.SourceType == TreasuryPostingService.SourceType && j.SourceId == mv.Id.ToString()),
            j => j.Lines.Any(l => l.AccountCode == "5060" && l.Debit == 30m));
        Assert.False((await agents.ApproveAsync(actor, s.Value.Id, true)).Succeeded);              // لا صرف مرتين
    }

    [Fact(DisplayName = "البيع: التذكرة تُنسب للوكيل المختار في نافذة البيع، وتبقى بلا وكيل إن لم يُختر")]
    public async Task Booking_AssignsAgent()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Buses.Add(new Bus { Number = "2616", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var agents = new AgentService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var agent = await agents.SaveAsync(actor, 0, "وكيل سوهاج", null, 10m, office.Id, null);
        Assert.True(agent.Succeeded, agent.Error);

        var trip = new Trip { Code = "T1", LineName = "خط", OriginCity = "سوهاج", DestinationCity = "رمسيس",
            DepartureAtUtc = now.AddHours(3), BusNumber = "2616", SeatCapacity = 50, TicketPrice = 100m,
            Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = now, CreatedByUserId = owner.Id };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        var booking = new BookingService(db, fx.Clock, audit);
        var withAgent = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب أول", PassengerPhone = "01000000001",
            PaidCash = 100m, AgentId = agent.Value!.Id
        }, actor);
        Assert.True(withAgent.Succeeded, withAgent.Error);
        Assert.Equal(agent.Value.Id, db.Tickets.Single(t => t.SeatNumber == 1).AgentId);

        var noAgent = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب ثان", PassengerPhone = "01000000002", PaidCash = 100m
        }, actor);
        Assert.True(noAgent.Succeeded, noAgent.Error);
        Assert.Null(db.Tickets.Single(t => t.SeatNumber == 2).AgentId);
    }
}
