using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قوالب الخط (طلب main ٢٧ ديسمبر): قالب محفوظ يملأ اسم الخط والمدينتين ووقت الانطلاق
/// في شاشة إنشاء الرحلة، وشاشة لإدارته، وسعر مقترح من تاريخ الرحلات.
/// القالب لا يُحذف: يُوقف ويُرجَع، وكل تغيير له سطر في سجل التدقيق.
/// </summary>
public class LineTemplateTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor owner, Actor clerk, Office office, LineTemplateService svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 8, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "LT", Name = "مكتب القوالب", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var svc = new LineTemplateService(db, fx.Clock, audit);
        var owner = new Actor(1, "owner", Role.Owner, "اختبار", office.Id);
        var clerk = new Actor(2, "clerk", Role.BookingClerk, "اختبار", office.Id);
        return (fx, db, owner, clerk, office, svc);
    }

    [Fact(DisplayName = "قالب الخط: يُحفظ ويظهر في القائمة ويُسجَّل في التدقيق")]
    public async Task Create_then_list_and_audit()
    {
        var (fx, db, owner, _, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var saved = await svc.SaveAsync(owner, 0, "القاهرة ← الإسكندرية ٨ ص", "القاهرة", "الإسكندرية", "08:00", 150m, office.Id);
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal("08:00", saved.Value!.DepartureTime);

        var list = await svc.ListAsync(owner);
        Assert.Single(list);
        Assert.Equal("القاهرة", list[0].OriginCity);
        Assert.Equal("الإسكندرية", list[0].DestinationCity);
        Assert.Equal(150m, list[0].TicketPrice);

        var log = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "LineTemplate")
            .OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("إضافة قالب خط", log.Action);
    }

    [Fact(DisplayName = "قالب الخط: يرفض الاسم الفارغ والمدينتين المتطابقتين والوقت الخطأ والتكرار")]
    public async Task Rejects_bad_input()
    {
        var (fx, db, owner, _, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        Assert.Equal("name_required", (await svc.SaveAsync(owner, 0, " ", "القاهرة", "الجيزة", "08:00", 0, office.Id)).Code);
        Assert.Equal("same_city", (await svc.SaveAsync(owner, 0, "قالب", "القاهرة", "القاهرة", "08:00", 0, office.Id)).Code);
        Assert.Equal("bad_time", (await svc.SaveAsync(owner, 0, "قالب", "القاهرة", "الجيزة", "25:00", 0, office.Id)).Code);
        Assert.Equal("bad_price", (await svc.SaveAsync(owner, 0, "قالب", "القاهرة", "الجيزة", "08:00", -1, office.Id)).Code);

        Assert.True((await svc.SaveAsync(owner, 0, "قالب", "القاهرة", "الجيزة", "08:00", 0, office.Id)).Succeeded);
        var dup = await svc.SaveAsync(owner, 0, "قالب", "القاهرة", "الجيزة", "08:00", 0, office.Id);
        Assert.False(dup.Succeeded);
        Assert.Equal("duplicate", dup.Code);
    }

    [Fact(DisplayName = "قالب الخط: الموظف لا يدير القوالب")]
    public async Task Clerk_cannot_manage()
    {
        var (fx, db, _, clerk, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var r = await svc.SaveAsync(clerk, 0, "قالب", "القاهرة", "الجيزة", "08:00", 0, office.Id);
        Assert.False(r.Succeeded);
        Assert.Equal("forbidden", r.Code);
        Assert.Empty(await db.LineTemplates.AsNoTracking().ToListAsync());
    }

    [Fact(DisplayName = "قالب الخط: الإيقاف لا يحذف — الصف يبقى ويُرجَع")]
    public async Task Deactivate_keeps_row()
    {
        var (fx, db, owner, _, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var id = (await svc.SaveAsync(owner, 0, "قالب", "القاهرة", "الجيزة", "08:00", 0, office.Id)).Value!.Id;
        Assert.True((await svc.SetActiveAsync(owner, id, false, "خط موقوف مؤقتًا")).Succeeded);

        var row = await db.LineTemplates.AsNoTracking().SingleAsync(t => t.Id == id);
        Assert.False(row.IsActive);
        Assert.NotNull(row.VoidedAtUtc);
        Assert.Equal(owner.UserId, row.VoidedByUserId);
        Assert.Empty(await svc.ListAsync(owner));
        Assert.Single(await svc.ListAsync(owner, includeInactive: true));

        Assert.True((await svc.SetActiveAsync(owner, id, true, null)).Succeeded);
        Assert.Single(await svc.ListAsync(owner));
        var back = await db.LineTemplates.AsNoTracking().SingleAsync(t => t.Id == id);
        Assert.Null(back.VoidedAtUtc);
    }

    [Fact(DisplayName = "السعر المقترح: متوسط آخر ١٠ رحلات سارية على نفس الخط")]
    public async Task Suggest_price_from_history()
    {
        var (fx, db, owner, _, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        foreach (var (price, status, day) in new[] { (100m, TripStatus.Completed, 20), (120m, TripStatus.Completed, 21), (140m, TripStatus.Completed, 22), (900m, TripStatus.Cancelled, 23) })
        {
            db.Trips.Add(new Trip
            {
                Code = "T" + day, LineName = "القاهرة ← الإسكندرية", OriginCity = "القاهرة", DestinationCity = "الإسكندرية",
                DepartureAtUtc = new DateTime(2026, 12, day, 6, 0, 0, DateTimeKind.Utc),
                ArrivalAtUtc = new DateTime(2026, 12, day, 9, 0, 0, DateTimeKind.Utc),
                SeatCapacity = 49, TicketPrice = price, Status = status, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow
            });
        }
        await db.SaveChangesAsync();

        var suggested = await svc.SuggestPriceAsync("القاهرة ← الإسكندرية");
        Assert.Equal(120m, suggested);   // الملغاة (٩٠٠) مستبعدة
    }

    [Fact(DisplayName = "السعر المقترح: بلا رحلات يُرجع سعر القالب، وبلا قالب صفر")]
    public async Task Suggest_price_falls_back()
    {
        var (fx, db, _, _, _, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        Assert.Equal(150m, await svc.SuggestPriceAsync("خط جديد", 150m));
        Assert.Equal(0m, await svc.SuggestPriceAsync("خط جديد", 0m));
        Assert.Equal(0m, await svc.SuggestPriceAsync(null, 0m));
    }

    [Theory(DisplayName = "وقت الانطلاق: يُطبَّع ويُرفض غير الصحيح")]
    [InlineData("8:05", true, "08:05")]
    [InlineData("08:00", true, "08:00")]
    [InlineData("23:59", true, "23:59")]
    [InlineData("24:00", false, "")]
    [InlineData("8", false, "")]
    [InlineData("", false, "")]
    public void Time_normalization(string raw, bool ok, string expected)
    {
        var parsed = LineTemplateService.TryNormalizeTime(raw, out var time);
        Assert.Equal(ok, parsed);
        Assert.Equal(expected, time);
    }

    [Fact(DisplayName = "السعر المقترح: تلميح لكل خط = متوسط الرحلات السارية، بلا الملغاة وبلا صفر")]
    public async Task Price_hints_per_line()
    {
        var (fx, db, _, _, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var rows = new[]
        {
            ("القاهرة ← الإسكندرية", 100m, TripStatus.Completed, 1),
            ("القاهرة ← الإسكندرية", 200m, TripStatus.Completed, 2),
            ("القاهرة ← الإسكندرية", 900m, TripStatus.Cancelled, 3),
            ("القاهرة ← أسيوط", 300m, TripStatus.Completed, 4),
            ("خط بلا سعر", 0m, TripStatus.Completed, 5)
        };
        foreach (var (line, price, status, day) in rows)
        {
            db.Trips.Add(new Trip
            {
                Code = "P" + day, LineName = line, OriginCity = "القاهرة", DestinationCity = "وجهة",
                DepartureAtUtc = new DateTime(2026, 12, day, 6, 0, 0, DateTimeKind.Utc),
                ArrivalAtUtc = new DateTime(2026, 12, day, 9, 0, 0, DateTimeKind.Utc),
                SeatCapacity = 49, TicketPrice = price, Status = status, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow
            });
        }
        await db.SaveChangesAsync();

        var hints = await svc.LinePriceHintsAsync();
        Assert.Equal(150m, hints["القاهرة ← الإسكندرية"]);
        Assert.Equal(300m, hints["القاهرة ← أسيوط"]);
        Assert.False(hints.ContainsKey("خط بلا سعر"));
    }
}
