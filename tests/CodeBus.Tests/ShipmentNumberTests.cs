using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٧٨ — رقم بوليصة متسلسل: SHP-{السنة}-{٦ أرقام}، يزيد واحدًا مع كل بوليصة،
/// وكل سنة تبدأ من جديد، والرقم يُستخدم في التتبع والطباعة.
/// </summary>
public class ShipmentNumberTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, ShipmentService shipments, Actor clerk, int officeId)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف حجز", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new ShipmentService(db, fx.Clock, audit),
            new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار", office.Id), office.Id);
    }

    [Fact(DisplayName = "البند ٧٨: أرقام البوليصات متسلسلة SHP-2026-000001 ثم 000002 بلا فجوة ولا تكرار")]
    public async Task Numbers_Are_Sequential()
    {
        var (fx, db, shipments, clerk, _) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var a = await shipments.AddAsync(clerk, "حمدي احمد", "01098558440", "محمود احمد", "01092424624", 1, 100m, true, null, null, null);
        var b = await shipments.AddAsync(clerk, "كريم حمدي", "01022422986", "كيمو", null, 2, 50m, false, null, null, null);
        var c = await shipments.AddAsync(clerk, "سيد علي", null, "مستلم ثالث", null, 1, 30m, false, null, null, null);
        Assert.True(a.Succeeded, a.Error); Assert.True(b.Succeeded, b.Error); Assert.True(c.Succeeded, c.Error);

        Assert.Equal("SHP-2026-000001", a.Value!.Code);
        Assert.Equal("SHP-2026-000002", b.Value!.Code);
        Assert.Equal("SHP-2026-000003", c.Value!.Code);
        Assert.Equal(3, await db.Shipments.Select(s => s.Code).Distinct().CountAsync());
    }

    [Fact(DisplayName = "البند ٧٨: الرقم المتسلسل يعمل في التتبع، والبوليصة القديمة برقمها العشوائي لا تُعاد تسميتها")]
    public async Task Sequential_Code_Tracks_And_Old_Code_Kept()
    {
        var (fx, db, shipments, clerk, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        // بوليصة قديمة برقم عشوائي (كما كانت تُنشأ قبل هذا البند).
        db.Shipments.Add(new Shipment
        {
            Code = "SHP-9F3A21BC", SenderName = "مرسل قديم", ReceiverName = "مستلم قديم",
            Pieces = 1, Amount = 40m, IsPaid = false, AtUtc = fx.Clock.UtcNow.AddDays(-3), OfficeId = officeId, UserId = clerk.UserId
        });
        await db.SaveChangesAsync();

        var added = await shipments.AddAsync(clerk, "حمدي احمد", null, "محمود احمد", null, 1, 70m, false, null, null, null);
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal("SHP-2026-000001", added.Value!.Code);

        // الرقم المتسلسل هو مرجع البوليصة في السجلات والخزينة، ويُطبع على الملصق.
        var stored = await db.Shipments.AsNoTracking().FirstAsync(s => s.Code == "SHP-2026-000001");
        Assert.Equal("محمود احمد", stored.ReceiverName);
        var auditLine = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.EntityType == "Shipment" && a.EntityId == stored.Id.ToString());
        Assert.NotNull(auditLine);

        var old = await db.Shipments.AsNoTracking().FirstAsync(s => s.Code == "SHP-9F3A21BC");
        Assert.Equal("SHP-9F3A21BC", old.Code);
    }
}
