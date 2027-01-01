using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// محادثة المكاتب (أمر المالك ٢٦ ديسمبر): رسالة لمكتب بعينه أو لمجموعة أو للكل،
/// «تم الاطلاع» لكل مكتب، شارة غير المقروء، ولا حذف (الإلغاء بحالة)، والمالك يرى الكل والمكتب يرى ما يخصه.
/// </summary>
public class OfficeMessageTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-omsg-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed record Fx(CodeBusDbContext Db, OfficeMessageService Svc, Actor Owner, Actor Said1, Actor Said2, Actor Cairo);

    private static async Task<Fx> SetupAsync(Clock clock)
    {
        var db = Db();
        var o1 = new Office { Code = "S1", Name = "مكتب طهطا", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        var o2 = new Office { Code = "S2", Name = "مكتب سوهاج", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        var o3 = new Office { Code = "C1", Name = "مكتب رمسيس", Group = "cairo", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.AddRange(o1, o2, o3);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o1.Id };
        var clerk1 = new AppUser { UserName = "clerk1", FullName = "موظف ١", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o1.Id };
        var clerk2 = new AppUser { UserName = "clerk2", FullName = "موظف ٢", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o2.Id };
        var clerk3 = new AppUser { UserName = "clerk3", FullName = "موظف ٣", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o3.Id };
        db.Users.AddRange(owner, clerk1, clerk2, clerk3);
        await db.SaveChangesAsync();
        return new Fx(db, new OfficeMessageService(db, clock, new AuditService(db, clock)),
            new Actor(owner.Id, "owner", Role.Owner, "اختبار", o1.Id),
            new Actor(clerk1.Id, "clerk1", Role.BookingClerk, "اختبار", o1.Id),
            new Actor(clerk2.Id, "clerk2", Role.BookingClerk, "اختبار", o2.Id),
            new Actor(clerk3.Id, "clerk3", Role.BookingClerk, "اختبار", o3.Id));
    }

    [Fact(DisplayName = "رسالة لمكتب بعينه: تظهر للمرسل والمستلم فقط، والمالك يراها، وشارة غير المقروء تعمل")]
    public async Task Direct_message_reaches_target_only_and_unread_badge_counts()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        var sent = await f.Svc.SendAsync(f.Said1, toOfficeId: 2, toGroup: null, tripId: null, busId: null, body: "خصّصوا لنا ٣ مقاعد رحلة الليل");
        Assert.True(sent.Ok, sent.Message);

        Assert.Single(await f.Svc.InboxAsync(f.Said1));   // المرسل يرى رسالته
        Assert.Single(await f.Svc.InboxAsync(f.Said2));   // المستلم يراها
        Assert.Empty(await f.Svc.InboxAsync(f.Cairo));    // مكتب آخر لا يراها
        Assert.Single(await f.Svc.InboxAsync(f.Owner));   // المالك يرى الكل

        Assert.Equal(1, await f.Svc.UnreadAsync(f.Said2));
        Assert.Equal(0, await f.Svc.UnreadAsync(f.Said1));
        Assert.Equal(0, await f.Svc.UnreadAsync(f.Cairo));

        var row = (await f.Svc.InboxAsync(f.Said2))[0];
        Assert.True(await f.Svc.MarkReadAsync(f.Said2, row.Id));
        Assert.Equal(0, await f.Svc.UnreadAsync(f.Said2));
    }

    [Fact(DisplayName = "رسالة لمجموعة الصعيد تصل مكاتب الصعيد وحدها، ورسالة «الكل» تصل الجميع")]
    public async Task Group_messages_reach_only_the_group_and_all_reaches_everyone()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        Assert.True((await f.Svc.SendAsync(f.Said1, null, "said", null, null, "تنبيه لمكاتب الصعيد")).Ok);
        Assert.Single(await f.Svc.InboxAsync(f.Said2));
        Assert.Empty(await f.Svc.InboxAsync(f.Cairo));

        Assert.True((await f.Svc.SendAsync(f.Said1, null, "all", null, null, "إعلان لكل المكاتب")).Ok);
        Assert.Single(await f.Svc.InboxAsync(f.Cairo));   // «الكل» وحدها، وليست رسالة الصعيد
    }

    [Fact(DisplayName = "لا حذف: الإلغاء بحالة وسبب، والسطر يبقى ظاهرًا «ملغاة»")]
    public async Task Cancel_keeps_the_row_with_reason()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        await f.Svc.SendAsync(f.Said1, 2, null, null, null, "رسالة ستُلغى");
        var row = (await f.Svc.InboxAsync(f.Said1))[0];

        Assert.False((await f.Svc.CancelAsync(f.Said1, row.Id, "")).Ok);       // بلا سبب لا إلغاء
        Assert.False((await f.Svc.CancelAsync(f.Said2, row.Id, "محاولة")).Ok); // مكتب آخر لا يلغي رسالتي
        Assert.True((await f.Svc.CancelAsync(f.Said1, row.Id, "خطأ في التوجيه")).Ok);

        var after = (await f.Svc.InboxAsync(f.Said1))[0];
        Assert.Equal("canceled", after.Status);
        Assert.Equal("خطأ في التوجيه", after.CancelReason);
        Assert.Equal(1, await f.Db.OfficeMessages.CountAsync());  // لم يُحذف صف
    }

    [Fact(DisplayName = "من قرأ: الإدارة ترى لكل مكتب تاريخ الاطلاع أو «لم يقرأ»")]
    public async Task Read_status_lists_every_target_office()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        await f.Svc.SendAsync(f.Said1, null, "said", null, null, "تعميم على الصعيد");
        var row = (await f.Svc.InboxAsync(f.Said1))[0];
        await f.Svc.MarkReadAsync(f.Said2, row.Id);

        var status = await f.Svc.ReadStatusAsync(row.Id);
        Assert.Equal(2, status.Count);                       // مكتبا الصعيد فقط
        Assert.Contains(status, s => s.Office == "مكتب سوهاج" && s.ReadAtUtc is not null);
        Assert.Contains(status, s => s.Office == "مكتب طهطا" && s.ReadAtUtc is null);
    }

    [Fact(DisplayName = "الرسالة تُربط برحلة أو حافلة، والربط الخاطئ يُرفض، وكل إرسال في سجل التغيير")]
    public async Task Message_links_trip_or_bus_and_is_audited()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = 1, IsActive = true, CreatedAtUtc = clock.UtcNow };
        f.Db.Buses.Add(bus);
        var trip = new Trip
        {
            Code = "T-MSG", LineName = "طهطا - رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = clock.UtcNow.AddHours(2), OfficeId = 1, SeatCapacity = 50, TicketPrice = 100m,
            Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        f.Db.Trips.Add(trip);
        await f.Db.SaveChangesAsync();

        Assert.True((await f.Svc.SendAsync(f.Said1, 2, null, trip.Id, bus.Id, "بخصوص هذه الرحلة")).Ok);
        Assert.False((await f.Svc.SendAsync(f.Said1, 2, null, 999999, null, "رحلة غير موجودة")).Ok);
        Assert.False((await f.Svc.SendAsync(f.Said1, null, null, null, null, "بلا جهة")).Ok);

        var logs = await f.Db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "OfficeMessage").ToListAsync();
        Assert.Single(logs);
        Assert.Contains("رسالة بين المكاتب", logs[0].Action);
    }

    [Fact(DisplayName = "الإعلان نوع مستقل: يظهر في شاشة الإعلانات وحدها، ولكل مكتب «تم الاطلاع» وعدد القراء يُحسب")]
    public async Task Announcement_is_a_separate_kind_with_read_tracking()
    {
        var clock = new Clock();
        var f = await SetupAsync(clock);
        using var _ = f.Db;

        Assert.True((await f.Svc.SendAsync(f.Owner, null, "all", null, null, "إعلان: إجازة الجمعة", default, "announcement")).Ok);
        Assert.True((await f.Svc.SendAsync(f.Said1, 2, null, null, null, "رسالة عادية")).Ok);

        Assert.Single(await f.Svc.InboxAsync(f.Owner, false, default, "announcement"));
        Assert.Single(await f.Svc.InboxAsync(f.Owner, false, default, "message"));

        var ann = (await f.Svc.InboxAsync(f.Said2, false, default, "announcement"))[0];
        Assert.Equal(0, await f.Svc.ReadCountAsync(ann.Id));
        await f.Svc.MarkReadAsync(f.Said2, ann.Id);
        Assert.Equal(1, await f.Svc.ReadCountAsync(ann.Id));

        var status = await f.Svc.ReadStatusAsync(ann.Id);
        Assert.Equal(3, status.Count);   // «كل المكاتب» = المكاتب الثلاثة
        Assert.Single(status.Where(s => s.ReadAtUtc is not null));
    }
}
