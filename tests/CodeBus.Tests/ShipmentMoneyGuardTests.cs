using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حماية الإيراد للبوليصة (قرار المالك ٢٨ ديسمبر، «توكل على الله»): بوليصة عليها حركة خزينة أو قيد
/// لا تُحذف «بلا أثر»، بل تُلغى بقيد عكسي يترك الأصل ويضيف حركة معاكسة وقيدًا متوازنًا.
/// </summary>
public class ShipmentMoneyGuardTests
{
    [Fact(DisplayName = "بوليصة: عليها حركة مالية لا تُحذف ويُقال السبب بالأرقام")]
    public async Task Shipment_With_Money_Is_Not_Deleted()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office) = await SeedAsync(db, fx);
        var svc = new ShipmentService(db, fx.Clock, new AuditService(db, fx.Clock));
        var s = (await svc.AddAsync(actor, "مرسل", "01000000001", "مستلم", "01000000002", 1, 250m, true, null, null, null)).Value!;

        var del = await svc.DeleteAsync(actor, s.Id, "محاولة حذف");
        Assert.False(del.Succeeded);
        Assert.Equal("has_money", del.Code);
        Assert.Contains("250", del.Error);
        Assert.NotNull(await db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == s.Id));
        var log = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Action == "منع حذف بوليصة عليها حركة مالية");
        Assert.NotNull(log);
        Assert.Contains(s.Code, log!.Details);
    }

    [Fact(DisplayName = "بوليصة: بلا حركة مالية تُحذف بلا أثر كما أمر المالك")]
    public async Task Shipment_Without_Money_Is_Deleted()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office) = await SeedAsync(db, fx);
        var svc = new ShipmentService(db, fx.Clock, new AuditService(db, fx.Clock));
        var s = (await svc.AddAsync(actor, "مرسل", "01000000001", "مستلم", "01000000002", 1, 0m, false, null, null, null)).Value!;

        var del = await svc.DeleteAsync(actor, s.Id, "حذف بلا أثر");
        Assert.True(del.Succeeded, del.Error);
        Assert.Null(await db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == s.Id));
    }

    [Fact(DisplayName = "بوليصة: الإبطال يترك الأصل ويضيف حركة معاكسة مربوطة به وقيدًا متوازنًا")]
    public async Task Void_Reverses_And_Keeps_Original()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office) = await SeedAsync(db, fx);
        var svc = new ShipmentService(db, fx.Clock, new AuditService(db, fx.Clock));
        var s = (await svc.AddAsync(actor, "مرسل", "01000000001", "مستلم", "01000000002", 1, 250m, true, null, null, null)).Value!;
        var original = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.ReferenceNumber == s.Code);

        var r = await svc.VoidAsync(actor, s.Id, "إلغاء للاختبار");
        Assert.True(r.Succeeded, r.Error);

        var all = await db.TreasuryTransactions.AsNoTracking().Where(t => t.ReferenceNumber == s.Code).ToListAsync();
        Assert.Equal(2, all.Count);
        var orig = all.First(t => t.Id == original.Id);
        Assert.NotNull(orig.ReversedAtUtc);                      // الأصل باقٍ ومعلَّم ملغى
        var rev = all.First(t => t.ReversalOfTransactionId == original.Id);
        Assert.Equal(250m, rev.Amount);
        Assert.Equal(LedgerDirection.Out, rev.Direction);

        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstOrDefaultAsync(e => e.SourceId == rev.Id.ToString());
        Assert.NotNull(entry);
        Assert.Equal(entry!.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));

        // البوليصة نفسها باقية ومُبطلَة، وسطر تدقيق واحد يحمل المبلغ والرمز
        var row = await db.Shipments.AsNoTracking().FirstAsync(x => x.Id == s.Id);
        Assert.NotNull(row.VoidedAtUtc);
        var log = await db.AuditLogs.AsNoTracking().FirstAsync(a => a.Action == "إبطال بوليصة شحن");
        Assert.Contains(s.Code, log.Details);
        Assert.Contains("قيد عكسي", log.Details);
    }

    private static async Task<(Actor actor, Office office)> SeedAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var office = new Office { Code = "SH1", Name = "مكتب الشحن", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerSH", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return (new Actor(user.Id, "ownerSH", Role.Owner, "اختبار", office.Id), office);
    }
}
