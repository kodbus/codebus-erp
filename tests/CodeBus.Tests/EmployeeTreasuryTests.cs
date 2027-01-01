using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// خزينة الموظف (قرار المالك ٢٤ ديسمبر): الحائز empId وإلا by، ولا رصيد مخزَّن،
/// وتسليم النقدية صفّان بنفس transferId فلا يتغيّر مجموع خزينة الفرع ولا يُنشأ قيد.
/// </summary>
public class EmployeeTreasuryTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Office Office, AppUser Owner, Actor Actor)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "ET", Name = "مكتب خزينة الموظف", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerET", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var clerk = new AppUser { UserName = "clerkET", FullName = "موظف القبض", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();
        return (fx, db, office, owner, new Actor(owner.Id, "ownerET", Role.Owner, "اختبار", office.Id));
    }

    [Fact(DisplayName = "تسليم نقدية: صفّان بنفس transferId، خزينة الفرع لا تتغيّر، ولا قيد يومية، ورصيد الحائز ينقص")]
    public async Task Delivery_Writes_Two_Rows_Without_Journal()
    {
        var (fx, db, office, owner, actor) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var clerk = await db.Users.AsNoTracking().FirstAsync(u => u.UserName == "clerkET");

        // مبيعات بيد الموظف: صفّان داخل باسمه
        db.TreasuryTransactions.Add(new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 700m, Category = "بيع تذكرة", Description = "بيع 1", UserId = clerk.Id, OfficeId = office.Id, ReferenceNumber = "T-1" });
        db.TreasuryTransactions.Add(new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 300m, Category = "بيع تذكرة", Description = "بيع 2", UserId = clerk.Id, OfficeId = office.Id, ReferenceNumber = "T-2" });
        await db.SaveChangesAsync();

        var officeNetBefore = (await db.TreasuryTransactions.AsNoTracking().ToListAsync())
            .Sum(m => m.Direction == LedgerDirection.In ? m.Amount : -m.Amount);

        var svc = new EmployeeTreasuryService(db, new AuditService(db, fx.Clock), fx.Clock);
        var entriesBefore = await db.JournalEntries.CountAsync();
        var holdings = await svc.HoldingsAsync();
        Assert.Equal(1000m, holdings.First(h => h.HolderUserId == clerk.Id).Holding);

        var delivery = await svc.DeliverAsync(actor, clerk.Id, office.Id, 600m, "تسليم وردية الصباح");
        Assert.True(delivery.Succeeded, delivery.Error);
        var transferId = delivery.Value!;

        var pair = await db.TreasuryTransactions.AsNoTracking().Where(m => m.TransferId == transferId).ToListAsync();
        Assert.Equal(2, pair.Count);
        Assert.Contains(pair, m => m.Direction == LedgerDirection.Out && m.EmployeeId == clerk.Id);
        Assert.Contains(pair, m => m.Direction == LedgerDirection.In && m.EmployeeId == null);

        var officeNetAfter = (await db.TreasuryTransactions.AsNoTracking().ToListAsync())
            .Sum(m => m.Direction == LedgerDirection.In ? m.Amount : -m.Amount);
        Assert.Equal(officeNetBefore, officeNetAfter);          // خزينة الفرع كما هي
        Assert.Equal(entriesBefore, await db.JournalEntries.CountAsync()); // لا قيد لتسليم النقدية

        var after = await svc.HoldingsAsync();
        Assert.Equal(400m, after.First(h => h.HolderUserId == clerk.Id).Holding);
        // صفّ الفرع في التسليم ليس بيد أحد: لا يظهر كحائز ولا يزيد رصيد من سلّم
        Assert.DoesNotContain(after, h => h.HolderUserId == actor.UserId && h.Holding != 0m);
    }

    [Fact(DisplayName = "يومية الموظف: رصيد أول اليوم والداخل والخارج والختامي وتحصيلات اليوم بالطرق")]
    public async Task Employee_Day_Journal()
    {
        var (fx, db, office, owner, actor) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var clerk = await db.Users.AsNoTracking().FirstAsync(u => u.UserName == "clerkET");
        var yesterday = fx.Clock.UtcNow.AddDays(-1);
        db.TreasuryTransactions.Add(new TreasuryTransaction { OccurredAtUtc = yesterday, Direction = LedgerDirection.In, Amount = 500m, Category = "بيع تذكرة", Description = "أمس", UserId = clerk.Id, OfficeId = office.Id, Method = "cash" });
        db.TreasuryTransactions.Add(new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 200m, Category = "بيع تذكرة", Description = "اليوم نقدي", UserId = clerk.Id, OfficeId = office.Id, Method = "cash" });
        db.TreasuryTransactions.Add(new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 100m, Category = "بيع تذكرة", Description = "اليوم محفظة", UserId = clerk.Id, OfficeId = office.Id, Method = "wallet" });
        await db.SaveChangesAsync();

        var svc = new EmployeeTreasuryService(db, new AuditService(db, fx.Clock), fx.Clock);
        var today = Fmt.ToCairo(fx.Clock.UtcNow).ToString("yyyy-MM-dd");
        var day = await svc.DayAsync(clerk.Id, today);

        Assert.Equal(500m, day.Opening);
        Assert.Equal(300m, day.In);
        Assert.Equal(0m, day.Out);
        Assert.Equal(800m, day.Closing);
        Assert.Contains(day.Collections, c => c.Method == "نقدي" && c.Amount == 200m);
        Assert.Contains(day.Collections, c => c.Method == "محفظة إلكترونية" && c.Amount == 100m);

        var delivered = await svc.DeliverAsync(actor, clerk.Id, office.Id, 300m, "تسليم");
        Assert.True(delivered.Succeeded, delivered.Error);
        var day2 = await svc.DayAsync(clerk.Id, today);
        Assert.Equal(300m, day2.Out);
        Assert.Equal(500m, day2.Closing);
        Assert.Contains(delivered.Value!, day2.TransferProofs);
        Assert.Equal("over_delivery", (await svc.DeliverAsync(actor, clerk.Id, office.Id, 9999m, "زائد")).Code);
    }
}
