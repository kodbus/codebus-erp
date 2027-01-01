using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر: زر «حذف البوليصة» — للمالك وحده، بسبب مكتوب، **بلا أثر**: تختفي من القوائم،
/// ويُزال أثرها المالي من الخزينة، ولا يُكتب سطر تدقيق. المبطلَة يجوز حذفها.
/// </summary>
public class ShipmentDeleteTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, ShipmentService svc, TreasuryService treasury, Actor owner, Actor clerk, int officeId)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF7", Name = "مكتب الحذف", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var ownerUser = new AppUser { UserName = "own7", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerkUser = new AppUser { UserName = "clk7", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(ownerUser, clerkUser);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new ShipmentService(db, fx.Clock, audit), new TreasuryService(db, fx.Clock, audit),
            new Actor(ownerUser.Id, "own7", Role.Owner, "اختبار", null),
            new Actor(clerkUser.Id, "clk7", Role.BookingClerk, "اختبار", office.Id), office.Id);
    }

    [Fact(DisplayName = "حذف بوليصة بلا مال: تختفي من القوائم، ولا يبقى لها أي سطر تدقيق — لا سطر الحذف ولا سطر الإنشاء")]
    public async Task Delete_Without_Money_Keeps_Audit_Line()
    {
        var (fx, db, svc, treasury, owner, clerk, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var before = await treasury.BalanceAsync(officeId);

        var added = await svc.AddAsync(clerk, "حمدي احمد", null, "محمود احمد", null, 1, 0m, false, null, null, null);
        Assert.True(added.Succeeded, added.Error);
        Assert.Single(await svc.RecentAsync(50, officeId));

        var deleted = await svc.DeleteAsync(owner, added.Value!.Id, "مسجَّلة بالخطأ");
        Assert.True(deleted.Succeeded, deleted.Error);

        Assert.Empty(await svc.RecentAsync(50, officeId));
        Assert.Null(await db.Shipments.AsNoTracking().FirstOrDefaultAsync(s => s.Id == added.Value!.Id));
        // أمر المالك: الحذف بلا أثر — لا سطر تدقيق إطلاقًا، ولا سطر الإنشاء القديم
        Assert.Empty(await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("حذف بوليصة")).ToListAsync());
        var sid = added.Value!.Id.ToString();
        Assert.Empty(await db.AuditLogs.AsNoTracking()
            .Where(a => (a.EntityType == "Shipment" && a.EntityId == sid) || a.Details.Contains(added.Value!.Code)).ToListAsync());
        Assert.Equal(before, await treasury.BalanceAsync(officeId));
    }

    [Fact(DisplayName = "حذف بوليصة مدفوعة: يُعكس مبلغها في الخزينة فيعود الرصيد كما كان")]
    public async Task Delete_Paid_Reverses_Treasury()
    {
        var (fx, db, svc, treasury, owner, clerk, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var before = await treasury.BalanceAsync(officeId);

        var added = await svc.AddAsync(clerk, "حمدي احمد", null, "محمود احمد", null, 2, 700m, true, null, null, null);
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal(700m, await treasury.BalanceAsync(officeId) - before);

        // قرار المالك ٢٨ ديسمبر (بنفس قاعدة الرحلات): بوليصة مدفوعة عليها حركة لا تُمحى —
        // تُلغى بقيد عكسي، فيعود رصيد الخزينة كما كان والأصل يبقى أثرًا.
        var del = await svc.DeleteAsync(owner, added.Value!.Id, "بوليصة فحص");
        Assert.False(del.Succeeded);
        Assert.Equal("has_money", del.Code);
        Assert.Equal(700m, await treasury.BalanceAsync(officeId) - before);   // الحذف لم يمسّ المال

        Assert.True((await svc.VoidAsync(owner, added.Value!.Id, "بوليصة فحص")).Succeeded);
        Assert.Equal(before, await treasury.BalanceAsync(officeId));          // الإبطال بقيد عكسي أعاد الرصيد
        Assert.Equal(2, await db.TreasuryTransactions.AsNoTracking().CountAsync(t => t.ReferenceNumber == added.Value!.Code));
        Assert.Single(await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("إبطال بوليصة")).ToListAsync());
    }

    [Fact(DisplayName = "الحذف يمحو سطر «تسجيل شحنة» القديم نفسه: لا يبقى للبوليصة ذكر في سجل التدقيق")]
    public async Task Delete_Removes_The_Creation_Audit_Line_Too()
    {
        var (fx, db, svc, treasury, owner, clerk, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        // بوليصة غير مدفوعة (بلا مال ولا قيد): تبقى قابلة للحذف «بلا أثر» كما أمر المالك،
        // وسطر «تسجيل شحنة» القديم يُمحى معها — أما المدفوعة فقد صار حذفها ممنوعًا (قرار ٢٨ ديسمبر).
        var added = await svc.AddAsync(clerk, "حمدي احمد", null, "محمود احمد", null, 1, 25m, false, null, null, null);
        Assert.True(added.Succeeded, added.Error);
        var code = added.Value!.Code;
        Assert.NotEmpty(await db.AuditLogs.AsNoTracking().Where(a => a.Details.Contains(code)).ToListAsync());

        Assert.True((await svc.DeleteAsync(owner, added.Value!.Id, "مسجَّلة بالخطأ")).Succeeded);
        Assert.Empty(await db.AuditLogs.AsNoTracking().Where(a => a.Details.Contains(code)).ToListAsync());
        Assert.Empty(await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "Shipment" && a.EntityId == added.Value!.Id.ToString()).ToListAsync());
    }

    [Fact(DisplayName = "الحذف للمالك وحده: المحاسب وموظف الحجز يُرفضان، والمبطلَة يجوز حذفها")]
    public async Task Delete_Owner_Only_And_Voided_Deletable()
    {
        var (fx, db, svc, treasury, owner, clerk, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var added = await svc.AddAsync(clerk, "حمدي احمد", null, "محمود احمد", null, 1, 50m, false, null, null, null);
        Assert.True(added.Succeeded, added.Error);

        var accountant = new Actor(owner.UserId, "acc", Role.Accountant, "اختبار", officeId);
        Assert.False((await svc.DeleteAsync(accountant, added.Value!.Id, "محاولة")).Succeeded);
        Assert.False((await svc.DeleteAsync(clerk, added.Value!.Id, "محاولة")).Succeeded);
        Assert.Single(await svc.RecentAsync(50, officeId));

        // بلا سبب مكتوب: مرفوض
        Assert.False((await svc.DeleteAsync(owner, added.Value!.Id, "  ")).Succeeded);

        // المبطلَة يجوز حذفها
        Assert.True((await svc.VoidAsync(clerk, added.Value!.Id, "فحص")).Succeeded);
        Assert.True((await svc.DeleteAsync(owner, added.Value!.Id, "إزالة المبطلَة")).Succeeded);
        Assert.Null(await db.Shipments.AsNoTracking().FirstOrDefaultAsync(s => s.Id == added.Value!.Id));
    }
}
