using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل: إلغاء تذكرة صيانة بقيد عكسي (قرار المالك ٢٨ ديسمبر) — لا محو لأمر شغل رُحّل قيده،
/// ويُنشأ قيد معاكس بنفس الحسابات والمبلغ، وتخرج التذكرة من القوائم ويبقى سطر تدقيق.
/// </summary>
public class TicketCancelReversalTests
{
    [Fact(DisplayName = "إلغاء تذكرة مرحّلة: قيد عكسي متوازن، الأصل باقٍ، وخروجها من القوائم")]
    public async Task Cancel_Posts_Reversal()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));

        // تذكرة دورية بمبلغ رمزي ١.٠٠ ثم اعتمادها ⇒ قيد مرحَّل
        var t = (await svc.CreateScheduledAsync(actor, bus.Id, "زيت", 1m, true, "تذكرة فحص — تُلغى")).Value!;
        var ok = await svc.ApproveAsync(actor, t.Id, true);
        Assert.True(ok.Succeeded, ok.Error);
        var approved = await db.MaintenanceTickets.AsNoTracking().FirstAsync(x => x.Id == t.Id);
        Assert.NotNull(approved.JournalEntryId);
        var entriesBefore = await db.JournalEntries.AsNoTracking().CountAsync();

        var r = await svc.CancelWithReversalAsync(actor, t.Id, "تذكرة فحص — تُلغى");
        Assert.True(r.Succeeded, r.Error);

        // قيد عكسي جديد، والأصل باقٍ
        Assert.Equal(entriesBefore + 1, await db.JournalEntries.AsNoTracking().CountAsync());
        var original = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstAsync(e => e.Id == approved.JournalEntryId);
        var rev = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstAsync(e => e.Memo.Contains("قيد عكسي") && e.Id != original.Id);
        Assert.Equal(original.Lines.Sum(l => l.Debit), rev.Lines.Sum(l => l.Credit));
        Assert.Equal(rev.Lines.Sum(l => l.Debit), rev.Lines.Sum(l => l.Credit));

        // خرجت من القوائم وبقيت في السجل
        Assert.Empty(await svc.ListAsync(actor));
        Assert.NotNull(await db.MaintenanceTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t.Id));
        Assert.Single(await db.AuditLogs.AsNoTracking().Where(a => a.Action == "إلغاء تذكرة صيانة بقيد عكسي").ToListAsync());
    }

    [Fact(DisplayName = "إلغاء تذكرة بلا قيد: تُوسم وتخرج من القوائم بلا قيد عكسي")]
    public async Task Cancel_Without_Entry_Just_Hides()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var t = (await svc.ReportFromFieldAsync(actor, bus.Id, "فرامل", "تذكرة فحص بلا مال", "سائق", null)).Value!;
        var entriesBefore = await db.JournalEntries.AsNoTracking().CountAsync();

        var r = await svc.CancelWithReversalAsync(actor, t.Id, "تذكرة فحص — تُلغى");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(entriesBefore, await db.JournalEntries.AsNoTracking().CountAsync());
        Assert.Empty(await svc.ListAsync(actor));
    }

    [Fact(DisplayName = "الإلغاء بقيد عكسي للمالك أو المدير فقط")]
    public async Task Cancel_Needs_Owner_Or_Manager()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (owner, office, bus) = await SeedAsync(db, fx);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var t = (await svc.ReportFromFieldAsync(owner, bus.Id, "فرامل", "تذكرة اختبار", "سائق", null)).Value!;
        var clerk = new Actor(999, "clerk", Role.BookingClerk, "اختبار", office.Id);
        var r = await svc.CancelWithReversalAsync(clerk, t.Id, "محاولة");
        Assert.False(r.Succeeded);
        Assert.Single(await svc.ListAsync(owner));
    }

    private static async Task<(Actor actor, Office office, Bus bus)> SeedAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var office = new Office { Code = "TC1", Name = "مكتب الإلغاء", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerTC", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerTC", Role.Owner, "اختبار", office.Id);
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "TC-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        return (actor, office, bus);
    }
}
