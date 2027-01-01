using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>صرف قطعة على تذكرة صيانة: قيد تلقائي مدين 5030 / دائن 1130، وإرجاعها قيد عكسي — لا حذف.</summary>
public class MaintenancePartsPostingTests
{
    [Fact(DisplayName = "قيد صرف القطع: 5030 مدين / 1130 دائن عند الصرف، والعكسي عند الإرجاع، والمخزون يتبع")]
    public async Task PartIssue_PostsEntry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "codebus-mparts-" + Guid.NewGuid().ToString("N"));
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
            var bus = new Bus { Number = "901", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
            db.Buses.Add(bus);
            await db.SaveChangesAsync();

            var audit = new AuditService(db, fx.Clock);
            var svc = new MaintenanceTicketService(db, fx.Clock, audit);
            var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

            var parts = new PartService(db, fx.Clock, audit);
            var part = await parts.AddAsync(actor, "فلتر زيت", "F-1", 10, 120m, 3, office.Id);
            Assert.True(part.Succeeded, part.Error);
            var partId = part.Value!.Id;

            var ticket = await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "زيت وفلاتر" });
            Assert.True(ticket.Succeeded, ticket.Error);

            var issued = await svc.AddPartAsync(actor, ticket.Value!.Id, partId, 2);
            Assert.True(issued.Succeeded, issued.Error);

            var allEntries = await db.JournalEntries.Include(e => e.Lines).AsNoTracking()
                .Where(e => e.SourceType == "maintenance" && e.SourceId == ticket.Value.Id.ToString()).ToListAsync();
            var entry = allEntries.FirstOrDefault();
            Assert.NotNull(entry);
            Assert.Equal(240m, entry!.Lines.Sum(l => l.Debit));
            Assert.Equal(240m, entry.Lines.Sum(l => l.Credit));
            Assert.Contains(entry.Lines, l => l.AccountCode == "5030" && l.Debit == 240m);
            Assert.Contains(entry.Lines, l => l.AccountCode == "1130" && l.Credit == 240m);

            var stock = await db.Parts.AsNoTracking().FirstAsync(p => p.Id == partId);
            Assert.Equal(8, stock.Quantity);

            // إرجاع السطر كله (القطعتين): قيد عكسي جديد بنفس القيمة، ولا يُحذف القيد الأول
            var line = await db.MaintenanceTicketParts.AsNoTracking().FirstAsync(l => l.TicketId == ticket.Value.Id);
            var back = await svc.ReturnPartAsync(actor, line.Id);
            Assert.True(back.Succeeded, back.Error);

            var entries = await db.JournalEntries.Include(e => e.Lines).AsNoTracking()
                .Where(e => e.SourceType == "maintenance" && e.SourceId == ticket.Value.Id.ToString()).ToListAsync();
            Assert.Equal(2, entries.Count);
            var reverse = entries.First(e => e.Id != entry.Id);
            Assert.Contains(reverse.Lines, l => l.AccountCode == "1130" && l.Debit == 240m);
            Assert.Contains(reverse.Lines, l => l.AccountCode == "5030" && l.Credit == 240m);

            var stockAfter = await db.Parts.AsNoTracking().FirstAsync(p => p.Id == partId);
            Assert.Equal(10, stockAfter.Quantity);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
