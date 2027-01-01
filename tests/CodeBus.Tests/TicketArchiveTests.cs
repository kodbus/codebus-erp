using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الأرشفة نقل لا حذف: العدد قبل = الحيّ بعد + المؤرشف، والتذكرة المؤرشفة تُرجَع بنفس بياناتها.</summary>
public class TicketArchiveTests
{
    private static DbContextOptions<CodeBus.Core.Data.CodeBusDbContext> Options(string dbPath)
    {
        var b = new DbContextOptionsBuilder<CodeBus.Core.Data.CodeBusDbContext>();
        CodeBus.Core.Data.DatabaseSetup.Configure(b, CodeBus.Core.Data.DbProvider.Sqlite, $"Data Source={dbPath}");
        return b.Options;
    }

    [Fact(DisplayName = "أرشفة التذاكر: نقل لا حذف — قبل = حيّ + مؤرشف، والاسترجاع يعيد نفس البيانات")]
    public async Task Archive_MovesAndRestores()
    {
        var dir = Path.Combine(Path.GetTempPath(), "codebus-arch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "codebus.db");
        try
        {
            var options = Options(dbPath);
            await using var fx = new TestDb();
            await using (var db = new CodeBus.Core.Data.CodeBusDbContext(options))
                await CodeBus.Core.Data.DatabaseInitializer.InitializeAsync(db);

            int oldTripId, newTripId, archivedTicketId;
            await using (var db = new CodeBus.Core.Data.CodeBusDbContext(options))
            {
                var office = new Office { Code = "A", Name = "مكتب اختبار", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
                db.Offices.Add(office);
                await db.SaveChangesAsync();
                var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
                db.Users.Add(owner);
                await db.SaveChangesAsync();

                var oldTrip = new Trip { Code = "T-OLD", LineName = "خط قديم", DepartureAtUtc = DateTime.UtcNow.AddDays(-400), OfficeId = office.Id, SeatCapacity = 50, Status = TripStatus.Scheduled, CreatedAtUtc = DateTime.UtcNow };
                var newTrip = new Trip { Code = "T-NEW", LineName = "خط حديث", DepartureAtUtc = DateTime.UtcNow.AddDays(-10), OfficeId = office.Id, SeatCapacity = 50, Status = TripStatus.Scheduled, CreatedAtUtc = DateTime.UtcNow };
                db.Trips.AddRange(oldTrip, newTrip);
                await db.SaveChangesAsync();
                oldTripId = oldTrip.Id; newTripId = newTrip.Id;

                var t1 = new Ticket { TicketNumber = "OLD-1", TripId = oldTripId, SeatNumber = 1, PassengerName = "راكب قديم", Price = 370m, PaidAmount = 370m, OfficeId = office.Id, IssuedByUserId = owner.Id, IssuedAtUtc = DateTime.UtcNow.AddDays(-400), Status = TicketStatus.Issued, PayMethod = "cash", BoardingTime = "18:30" };
                var t2 = new Ticket { TicketNumber = "NEW-1", TripId = newTripId, SeatNumber = 2, PassengerName = "راكب حديث", Price = 200m, PaidAmount = 100m, OfficeId = office.Id, IssuedByUserId = owner.Id, IssuedAtUtc = DateTime.UtcNow.AddDays(-10), Status = TicketStatus.Issued };
                db.Tickets.AddRange(t1, t2);
                await db.SaveChangesAsync();
                archivedTicketId = t1.Id;

                var audit = new AuditService(db, fx.Clock);
                var svc = new TicketArchiveService(db, audit, fx.Clock);
                var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

                var before = await db.Tickets.CountAsync();
                Assert.Equal(1, await svc.ArchivableCountAsync(365));

                var result = await svc.ArchiveAsync(actor, 365);
                Assert.True(result.Succeeded, result.Error);
                Assert.Equal(1, result.Value!.Moved);
                Assert.Equal(before, result.Value.TotalBefore);

                var live = await db.Tickets.CountAsync();
                var archived = (await svc.ListAsync(50)).Count;
                Assert.Equal(1, live);
                Assert.Equal(1, archived);
                Assert.Equal(before, live + archived);   // قبل = حيّ + مؤرشف

                var rows = await svc.ListAsync(50);
                var row = Assert.Single(rows);
                Assert.Equal("OLD-1", row.TicketNumber);
                Assert.Equal(370m, row.Amount);

                var restored = await svc.RestoreAsync(actor, row.Id);
                Assert.True(restored.Succeeded, restored.Error);
                var back = await db.Tickets.AsNoTracking().FirstAsync(t => t.TicketNumber == "OLD-1");
                Assert.Equal(370m, back.Price);
                Assert.Equal(370m, back.PaidAmount);
                Assert.Equal("18:30", back.BoardingTime);
                Assert.Equal("cash", back.PayMethod);
                Assert.Equal(2, await db.Tickets.CountAsync());
                Assert.Empty(await svc.ListAsync(50));
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
