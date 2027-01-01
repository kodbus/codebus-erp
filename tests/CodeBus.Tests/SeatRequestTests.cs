using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب مقعد من مكتب آخر (أمر المالك ٢٦ ديسمبر): لا حجز بلا قبول، وعند القبول تُصدر التذاكر
/// باسم المكتب الطالب ويُقيَّد المبلغ في خزنته، ويظهر الطلب في سجل الطرفين، ولا حذف.
/// </summary>
public class SeatRequestTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc); }

    private sealed record Fx(CodeBusDbContext Db, SeatRequestService Svc, Actor Asking, Actor Owner, Trip Trip, int AskingOfficeId);

    private static async Task<Fx> SetupAsync(Clock clock)
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-sreq-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        var o1 = new Office { Code = "A1", Name = "مكتب طالب", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        var o2 = new Office { Code = "B1", Name = "مكتب الرحلة", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var u1 = new AppUser { UserName = "clerkA", FullName = "موظف أ", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o1.Id };
        var u2 = new AppUser { UserName = "clerkB", FullName = "موظف ب", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o2.Id };
        db.Users.AddRange(u1, u2);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = o2.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();   // الحافلة أولًا: للرحلة مفتاح أجنبي عليها
        var trip = new Trip
        {
            Code = "T-SR", LineName = "طهطا - رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = clock.UtcNow.AddHours(3), OfficeId = o2.Id, BusId = bus.Id, SeatCapacity = 50,
            TicketPrice = 150m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return new Fx(db, new SeatRequestService(db, clock, new AuditService(db, clock)),
            new Actor(u1.Id, "clerkA", Role.BookingClerk, "اختبار", o1.Id),
            new Actor(u2.Id, "clerkB", Role.BookingClerk, "اختبار", o2.Id), trip, o1.Id);
    }

    [Fact(DisplayName = "طلب مقعد من مكتب آخر يُسجَّل بانتظار الرد ولا يُصدر تذكرة قبل القبول")]
    public async Task Request_creates_pending_without_booking()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        var r = await f.Svc.CreateAsync(f.Asking, f.Trip.Id, 3, "راكب", "محتاجين ٣ مقاعد");
        Assert.True(r.Ok, r.Message);
        Assert.Equal(0, await f.Db.Tickets.CountAsync());       // لا حجز بلا قبول
        var row = (await f.Svc.ListAsync(f.Owner))[0];
        Assert.Equal("pending", row.Status);
        Assert.Equal(3, row.Count);
    }

    [Fact(DisplayName = "القبول يُصدر التذاكر باسم المكتب الطالب ويقيّد المبلغ في خزنته، والطلب يظهر للطرفين")]
    public async Task Accept_books_for_asking_office_and_records_amount()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        var created = await f.Svc.CreateAsync(f.Asking, f.Trip.Id, 2, "راكب مجموعة", null);
        Assert.True(created.Ok, created.Message);

        var acc = await f.Svc.AcceptAsync(f.Owner, created.Id);
        Assert.True(acc.Ok, acc.Message);

        var tickets = await f.Db.Tickets.AsNoTracking().ToListAsync();
        Assert.Equal(2, tickets.Count);
        Assert.All(tickets, t => Assert.Equal(f.AskingOfficeId, t.OfficeId));   // باسم المكتب الطالب
        Assert.Equal(300m, tickets.Sum(t => t.Price - t.Discount));

        var row = (await f.Svc.ListAsync(f.Asking))[0];
        Assert.Equal("accepted", row.Status);
        Assert.Equal(300m, row.Amount);
        Assert.False(string.IsNullOrWhiteSpace(row.TicketNumbers));

        // القبول مرة أخرى مرفوض
        Assert.False((await f.Svc.AcceptAsync(f.Owner, created.Id)).Ok);
    }

    [Fact(DisplayName = "الرفض يحتاج سببًا، ولا يقبل أو يرفض إلا مكتب الرحلة، والإلغاء بحالة بلا حذف")]
    public async Task Reject_needs_reason_and_only_trip_office_decides()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        var created = await f.Svc.CreateAsync(f.Asking, f.Trip.Id, 1, null, null);
        Assert.True(created.Ok, created.Message);

        // المكتب الطالب لا يقبل طلبه بنفسه
        Assert.False((await f.Svc.AcceptAsync(f.Asking, created.Id)).Ok);
        // الرفض بلا سبب مرفوض
        Assert.False((await f.Svc.RejectAsync(f.Owner, created.Id, "")).Ok);

        Assert.True((await f.Svc.RejectAsync(f.Owner, created.Id, "الرحلة مكتملة")).Ok);
        var row = (await f.Svc.ListAsync(f.Asking))[0];
        Assert.Equal("rejected", row.Status);
        Assert.Equal("الرحلة مكتملة", row.DecisionNote);
        Assert.Equal(1, await f.Db.SeatRequests.CountAsync());   // لا حذف
        Assert.Equal(0, await f.Db.Tickets.CountAsync());
    }

    [Fact(DisplayName = "التسوية تُنشئ قيدين متوازنين ويصير المستحق في 2070 صفرًا بعدها")]
    public async Task Settlement_posts_balanced_entries_and_clears_2070()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;
        // حساب 2070 مُدرَج في دليل الحسابات (يُزرع عند تهيئة القاعدة الحيّة)
        Assert.Contains(CodeBus.Core.Services.AccountService.Seed, a => a.Code == "2070");

        var created = await f.Svc.CreateAsync(f.Asking, f.Trip.Id, 2, "راكب", null);
        Assert.True(created.Ok, created.Message);
        Assert.True((await f.Svc.AcceptAsync(f.Owner, created.Id)).Ok);

        // بعد القبول: 2070 دائن بقيمة التذاكر
        var lines2070 = await f.Db.JournalLines.Where(l => l.AccountCode == "2070").ToListAsync();
        var credit2070 = lines2070.Sum(l => l.Credit - l.Debit);
        Assert.Equal(300m, credit2070);

        var admin = new Actor(f.Owner.UserId, f.Owner.UserName, Role.Owner, "اختبار", f.Owner.OfficeId);
        var settled = await f.Svc.SettleAsync(admin, created.Id, "تحويل بنكي ١٢٣");
        Assert.True(settled.Ok, settled.Message);

        // بعد التسوية: 2070 صفر
        var lines2070b = await f.Db.JournalLines.Where(l => l.AccountCode == "2070").ToListAsync();
        var net2070 = lines2070b.Sum(l => l.Credit - l.Debit);
        Assert.Equal(0m, net2070);

        // كل قيد متوازن: مجموع المدين = مجموع الدائن
        var entries = await f.Db.JournalEntries.AsNoTracking().ToListAsync();
        foreach (var e in entries)
        {
            var lines = await f.Db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == e.Id).ToListAsync();
            Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        }

        // التسوية مرة ثانية مرفوضة، والسطر باقٍ
        Assert.False((await f.Svc.SettleAsync(admin, created.Id, "مرة أخرى")).Ok);
        Assert.Equal(1, await f.Db.SeatRequests.CountAsync());
    }
}
