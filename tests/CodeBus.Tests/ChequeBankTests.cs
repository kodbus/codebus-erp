using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تحصيل الشيك بنكيًا (قرار المالك ٢٥ ديسمبر): مدين البنك ١٠٢٠ / دائن الذمم ١١٠٠، بلا خزنة،
/// والتحصيل النقدي يبقى على الخزنة، ولا يُحصَّل الشيك مرتين، والصادر لا يُحصَّل بنكيًا.
/// </summary>
public class ChequeBankTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Actor Actor, ChequeService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "CB1", Name = "مكتب شيكات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "cbOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "cbOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var svc = new ChequeService(db, fx.Clock, audit);
        return new Fx(fx, db, actor, svc);
    }

    [Fact(DisplayName = "شيك وارد يُحصَّل بنكيًا: الحالة محصَّل والقيد مدين 1020 / دائن 1100 بلا خزنة")]
    public async Task Bank_Collection_Posts_Bank_Debit()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var created = await f.Svc.CreateAsync(f.Actor, new ChequeService.ChequeInput
        {
            Direction = (int)ChequeDirection.Incoming, BankName = "بنك مصر", Number = "CH-9001",
            Party = "عميل", Amount = 2500m, DueDate = "2026-12-28"
        });
        Assert.True(created.Succeeded, created.Error);

        var r = await f.Svc.CollectToBankAsync(f.Actor, created.Value!.Id);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(ChequeStatus.Collected, r.Value!.Status);

        var move = await f.Ctx.TreasuryTransactions.AsNoTracking().SingleAsync(m => m.ReferenceNumber == $"CHQ-{created.Value!.Id}");
        Assert.Equal("bank", move.Method);
        Assert.Null(move.CashBoxId);
        var entry = await f.Ctx.JournalEntries.AsNoTracking()
            .Include(e => e.Lines)
            .FirstOrDefaultAsync(e => e.SourceId == move.Id.ToString());
        Assert.NotNull(entry);
        Assert.Contains(entry!.Lines, l => l.AccountCode == "1020" && l.Debit == 2500m);
        Assert.Contains(entry.Lines, l => l.AccountCode == "1100" && l.Credit == 2500m);

        var twice = await f.Svc.CollectToBankAsync(f.Actor, created.Value!.Id);
        Assert.False(twice.Succeeded);
    }

    [Fact(DisplayName = "الشيك الصادر لا يُحصَّل بنكيًا — يُصرف من الخزنة")]
    public async Task Outgoing_Cannot_Be_Collected_To_Bank()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var created = await f.Svc.CreateAsync(f.Actor, new ChequeService.ChequeInput
        {
            Direction = (int)ChequeDirection.Outgoing, BankName = "بنك مصر", Number = "CH-9002",
            Party = "مورد", Amount = 700m, DueDate = "2026-12-30"
        });
        Assert.True(created.Succeeded, created.Error);
        var r = await f.Svc.CollectToBankAsync(f.Actor, created.Value!.Id);
        Assert.False(r.Succeeded);
        Assert.Equal("not_incoming", r.Code);
    }
}
