using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// شرط القبول الأساسي: حجز نفس الكرسي من جهازين في نفس اللحظة.
/// كل محاولة تعمل على اتصال وقاعدة سياق مستقلة (كما لو كانت جهازًا آخر)، والقيد الفريد في قاعدة البيانات هو الحكم.
/// </summary>
public class BookingConcurrencyTests
{
    [Fact(DisplayName = "حجز نفس الكرسي من ٨ أجهزة في نفس اللحظة: واحد ينجح فقط والباقي يُرفض برسالة واضحة")]
    public async Task SameSeat_FromEightDevices_OnlyOneWins()
    {
        await using var fixture = new TestDb();
        int tripId;
        int clerkId;
        int officeId;
        const int attempts = 8;
        const int seat = 7;

        await using (var setup = await fixture.CreateAsync())
        {
            var ids = await Fixtures.SeedAsync(setup, fixture, capacity: 40, price: 150m);
            tripId = ids.TripId;
            clerkId = ids.ClerkId;
            officeId = ids.OfficeId;
        }

        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = new List<Task<(bool ok, string code, string error, string ticket)>>();

        for (var i = 0; i < attempts; i++)
        {
            var passenger = $"راكب رقم {i + 1}";
            tasks.Add(Task.Run(async () =>
            {
                await using var db = fixture.NewContext();
                var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
                await gate.Task;
                var result = await booking.BookSeatAsync(
                    new BookSeatRequest { TripId = tripId, SeatNumber = seat, PassengerName = passenger },
                    new Actor(clerkId, "clerk", Role.BookingClerk, $"جهاز-{passenger}", officeId));
                return (result.Succeeded, result.Code, result.Error, result.Value?.TicketNumber ?? "");
            }));
        }

        gate.SetResult(true);
        var results = await Task.WhenAll(tasks);

        var winners = results.Where(r => r.ok).ToList();
        var losers = results.Where(r => !r.ok).ToList();

        Assert.Single(winners);
        Assert.Equal(attempts - 1, losers.Count);
        Assert.All(losers, r => Assert.Equal("seat_taken", r.code));
        Assert.All(losers, r => Assert.Contains("محجوز بالفعل", r.error));

        await using var check = fixture.NewContext();
        var tickets = await check.Tickets.Where(t => t.TripId == tripId && t.Status == TicketStatus.Issued).ToListAsync();
        Assert.Single(tickets);
        Assert.Equal(seat, tickets[0].SeatNumber);
        Assert.Equal(winners[0].ticket, tickets[0].TicketNumber);

        var allocations = await check.SeatAllocations.Where(a => a.TripId == tripId).ToListAsync();
        Assert.Single(allocations);

        var treasury = await new TreasuryService(check, fixture.Clock, new AuditService(check, fixture.Clock)).SummaryAsync();
        Assert.Equal(150m, treasury.Balance);
        Assert.Equal(1, treasury.Count);

        var auditCount = await check.AuditLogs.CountAsync(a => a.Action == "حجز تذكرة");
        Assert.Equal(1, auditCount);
    }

    [Fact(DisplayName = "حجز ٢٠ كرسيًا مختلفًا في نفس اللحظة على رحلة سعتها ٢٠: كلها تنجح والرصيد يساوي ٢٠ تذكرة")]
    public async Task DifferentSeats_InParallel_AllSucceed()
    {
        await using var fixture = new TestDb();
        int tripId;
        int clerkId;
        int officeId;

        await using (var setup = await fixture.CreateAsync())
        {
            var ids = await Fixtures.SeedAsync(setup, fixture, capacity: 20, price: 50m);
            tripId = ids.TripId;
            clerkId = ids.ClerkId;
            officeId = ids.OfficeId;
        }

        var tasks = Enumerable.Range(1, 20).Select(seat => Task.Run(async () =>
        {
            await using var db = fixture.NewContext();
            var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
            var result = await booking.BookSeatAsync(
                new BookSeatRequest { TripId = tripId, SeatNumber = seat, PassengerName = $"راكب {seat}" },
                new Actor(clerkId, "clerk", Role.BookingClerk, "جهاز", officeId));
            return result;
        })).ToList();

        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.True(r.Succeeded, r.Error));

        await using var check = fixture.NewContext();
        Assert.Equal(20, await check.SeatAllocations.CountAsync(a => a.TripId == tripId));
        var treasury = await new TreasuryService(check, fixture.Clock, new AuditService(check, fixture.Clock)).SummaryAsync();
        Assert.Equal(1000m, treasury.Balance);
    }
}
