using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>حالة تذكرة الصيانة: مفتوحة → قيد العمل → منجزة، مع منع الرجوع بعد الإنجاز.</summary>
public class MaintenanceStatusTests
{
    [Fact(DisplayName = "تذكرة الصيانة: بدء العمل ينقلها إلى «قيد العمل»، والإنجاز يمنع البدء بعدها")]
    public async Task Start_ThenClose()
    {
        var dir = Path.Combine(Path.GetTempPath(), "codebus-maint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "codebus.db");
        try
        {
            var builder = new DbContextOptionsBuilder<CodeBus.Core.Data.CodeBusDbContext>();
            CodeBus.Core.Data.DatabaseSetup.Configure(builder, CodeBus.Core.Data.DbProvider.Sqlite, $"Data Source={dbPath}");
            var options = builder.Options;
            await using var fx = new TestDb();
            await using var db = new CodeBus.Core.Data.CodeBusDbContext(options);
            await CodeBus.Core.Data.DatabaseInitializer.InitializeAsync(db);

            var office = new Office { Code = "A", Name = "مكتب اختبار", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
            db.Users.Add(owner);
            var bus = new Bus { Number = "900", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
            db.Buses.Add(bus);
            await db.SaveChangesAsync();

            var audit = new AuditService(db, fx.Clock);
            var svc = new MaintenanceTicketService(db, fx.Clock, audit);
            var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

            var created = await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput
            {
                BusId = bus.Id,
                FaultType = "فرامل",
                Description = "صوت عند الفرملة",
                TechnicianName = "فني تجربة"
            });
            Assert.True(created.Succeeded, created.Error);
            var ticket = created.Value!;
            Assert.Equal(MaintenanceTicketStatus.Open, ticket.Status);
            Assert.Equal("مفتوحة", MaintenanceStatusNames.Of(ticket.Status));

            var started = await svc.StartAsync(actor, ticket.Id);
            Assert.True(started.Succeeded, started.Error);
            var afterStart = await db.MaintenanceTickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
            Assert.Equal(MaintenanceTicketStatus.InProgress, afterStart.Status);
            Assert.Equal("قيد العمل", MaintenanceStatusNames.Of(afterStart.Status));

            var closed = await svc.CloseAsync(actor, ticket.Id, "تم الإصلاح");
            Assert.True(closed.Succeeded, closed.Error);
            var afterClose = await db.MaintenanceTickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
            Assert.Equal(MaintenanceTicketStatus.Closed, afterClose.Status);
            Assert.Equal("منجزة", MaintenanceStatusNames.Of(afterClose.Status));

            var startAgain = await svc.StartAsync(actor, ticket.Id);
            Assert.False(startAgain.Succeeded);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
