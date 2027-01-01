using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// «حركات بلا قيد» (قرار المالك ٢٥ ديسمبر): التقرير يسرد كل حركة خزينة بلا قيد مقابل بأرقامها،
/// ولا يُنشئ قيدًا ولا يصحّح شيئًا. الحركة المُرحَّلة لا تظهر، والفلاتر تحترم المكتب.
/// </summary>
public class UnpostedTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Office Other, Actor Owner, UnpostedService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "UA", Name = "مكتب أ", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var other = new Office { Code = "UB", Name = "مكتب ب", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(office, other);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "upOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "upOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        return new Fx(fx, db, office, other, actor, new UnpostedService(db));
    }

    [Fact(DisplayName = "حركة بلا قيد تظهر بأرقامها، والمُرحَّلة لا تظهر")]
    public async Task Only_Unposted_Movements_Are_Listed()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        // حركة مُرحَّلة عبر خدمة الترحيل العادية.
        var posted = new TreasuryTransaction
        {
            OccurredAtUtc = f.Db.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 150m, Method = "cash",
            Category = "بيع تذكرة", Description = "مُرحَّلة", OfficeId = f.Office.Id, UserId = f.Owner.UserId,
            ReferenceNumber = "T-POSTED"
        };
        f.Ctx.TreasuryTransactions.Add(posted);
        await f.Ctx.SaveChangesAsync();
        await TreasuryPostingService.PostNewAsync(f.Ctx, new[] { posted }, f.Db.Clock);

        // حركة بلا قيد: صف قديم/مستورد أُدخل خامًا (DbContext يمرّر كل صف جديد على الترحيل تلقائيًا،
        // فالصف الذي يبقى بلا قيد لا يأتي إلا من بيانات قديمة أو استيراد مباشر).
        var orphanId = await InsertRawAsync(f, f.Office.Id, 370m, outDirection: true, "OLD-1");

        var (rows, totals) = await f.Svc.ListAsync(null);
        Assert.Single(rows);
        Assert.Equal(orphanId, rows[0].Id);
        Assert.Equal(370m, rows[0].Amount);
        Assert.Equal("خارج", rows[0].DirectionName);
        Assert.Equal("مكتب أ", rows[0].OfficeName);
        Assert.Equal(1, totals.Count);
        Assert.Equal(0m, totals.In);
        Assert.Equal(370m, totals.Out);

        // الفلتر بالمكتب: مكتب بلا حركات = لا صفوف.
        var (otherRows, otherTotals) = await f.Svc.ListAsync(f.Other.Id);
        Assert.Empty(otherRows);
        Assert.Equal(0, otherTotals.Count);
    }

    [Fact(DisplayName = "التقرير لا ينشئ قيودًا: عدد القيود قبل القراءة وبعدها واحد")]
    public async Task Report_Does_Not_Create_Entries()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await InsertRawAsync(f, f.Office.Id, 100m, outDirection: false, "OLD-2");
        var before = await f.Ctx.JournalEntries.CountAsync();
        var (rows, _) = await f.Svc.ListAsync(null);
        var after = await f.Ctx.JournalEntries.CountAsync();
        Assert.Single(rows);
        Assert.Equal(before, after);
    }

    /// <summary>صف خزينة خام بلا قيد — كما يصل من استيراد أو ترحيل قديم.</summary>
    private static async Task<int> InsertRawAsync(Fx f, int officeId, decimal amount, bool outDirection, string reference)
    {
        var dir = outDirection ? 2 : 1;
        var at = f.Db.Clock.UtcNow.AddHours(-2).ToString("yyyy-MM-dd HH:mm:ss");
        await f.Ctx.Database.ExecuteSqlRawAsync(
            "INSERT INTO TreasuryTransactions (OccurredAtUtc,Direction,Amount,Category,Description,UserId,ReferenceNumber,OfficeId,Method) " +
            "VALUES ({0},{1},{2},{3},{4},{5},{6},{7},{8})",
            at, dir, amount.ToString(System.Globalization.CultureInfo.InvariantCulture), "حركة قديمة", "بلا قيد",
            f.Owner.UserId, reference, officeId, "cash");
        return await f.Ctx.TreasuryTransactions.AsNoTracking().Where(m => m.ReferenceNumber == reference)
            .Select(m => m.Id).FirstAsync();
    }
}
