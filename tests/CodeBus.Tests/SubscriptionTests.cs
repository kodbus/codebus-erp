using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الاشتراكات: البيع يُقيَّد مرة واحدة في الخزينة ويحسب نهاية المدة من الباقة،
/// والإلغاء يردّ قيمة الرحلات المتبقية فقط، ولا يُكرَّر، ولا يُردّ لاشتراك منتهٍ.
/// </summary>
public class SubscriptionTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, SubscriptionService subs, Actor owner, Office office)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var subs = new SubscriptionService(db, fx.Clock, new AuditService(db, fx.Clock));
        return (fx, db, subs, new Actor(owner.Id, "owner", Role.Owner, "اختبار"), office);
    }

    [Fact(DisplayName = "الاشتراكات: بيع يقيّد المبلغ مرة واحدة، ونهاية المدة من الباقة، والرفض للبيانات الناقصة")]
    public async Task Sell_PostsTreasuryOnce()
    {
        var (fx, db, subs, owner, office) = await Setup();
        await using var _fx = fx;

        var pkg = await subs.SavePackageAsync(owner, 0, new PackageRequest { Name = "شهري ١٠ رحلات", Months = 1, Price = 1500m, Trips = 10 });
        Assert.True(pkg.Succeeded, pkg.Error);

        var noName = await subs.SellAsync(owner, new SellSubscriptionRequest { CustomerName = "", Phone = "01000000000", PackageId = pkg.Value!.Id, Trips = 10, Price = 1500m });
        Assert.Equal("invalid_name", noName.Code);

        var badPhone = await subs.SellAsync(owner, new SellSubscriptionRequest { CustomerName = "كريم", Phone = "12", PackageId = pkg.Value!.Id, Trips = 10, Price = 1500m });
        Assert.Equal("invalid_phone", badPhone.Code);

        var sold = await subs.SellAsync(owner, new SellSubscriptionRequest
        {
            CustomerName = "كريم حمدي", Phone = "01022422986", PackageId = pkg.Value!.Id,
            StartDate = "2026-12-21", Trips = 10, Price = 1500m, PaymentMethod = "نقدي"
        });
        Assert.True(sold.Succeeded, sold.Error);
        Assert.Equal(new DateTime(2027, 1, 21, 0, 0, 0, DateTimeKind.Utc), sold.Value!.EndDate);
        Assert.Equal(10, sold.Value.TripsLeft);

        var movements = await db.TreasuryTransactions.AsNoTracking().ToListAsync();
        Assert.Single(movements);
        Assert.Equal(LedgerDirection.In, movements[0].Direction);
        Assert.Equal(1500m, movements[0].Amount);
        Assert.Equal("اشتراك", movements[0].Category);
        Assert.Equal(office.Id, movements[0].OfficeId);
        Assert.Equal(movements[0].Id, sold.Value.TreasuryTransactionId);
    }

    [Fact(DisplayName = "الاشتراكات: الإلغاء يردّ قيمة المتبقي فقط، ولا يُكرَّر، ومنتهي المدة لا يُردّ عنه")]
    public async Task Cancel_RefundsRemainingOnly()
    {
        var (fx, db, subs, owner, _) = await Setup();
        await using var _fx = fx;

        var pkg = (await subs.SavePackageAsync(owner, 0, new PackageRequest { Name = "ربع سنوي ٤٠", Months = 3, Price = 4000m, Trips = 40 })).Value!;
        var sold = (await subs.SellAsync(owner, new SellSubscriptionRequest
        {
            CustomerName = "حجاج", Phone = "01025032878", PackageId = pkg.Id, StartDate = "2026-12-21", Trips = 40, Price = 4000m
        })).Value!;

        // استُخدمت ٤ رحلات: المتبقي ٣٦، والمردود 4000 ÷ 40 × 36 = 3600.
        var row = await db.Subscriptions.FirstAsync(s => s.Id == sold.Id);
        row.Used = 4;
        await db.SaveChangesAsync();

        var preview = subs.RefundPreview(row);
        Assert.Equal(36, preview.Left);
        Assert.Equal(3600m, preview.Amount);

        var cancelled = await subs.CancelAsync(owner, sold.Id, true, "طلب العميل");
        Assert.True(cancelled.Succeeded, cancelled.Error);
        Assert.Equal("refunded", cancelled.Value!.Status);
        Assert.Equal(3600m, cancelled.Value.RefundAmount);

        var outs = await db.TreasuryTransactions.AsNoTracking().Where(t => t.Direction == LedgerDirection.Out).ToListAsync();
        Assert.Single(outs);
        Assert.Equal(3600m, outs[0].Amount);
        Assert.Equal("استرداد اشتراك", outs[0].Category);

        // لا إلغاء مرتين.
        var again = await subs.CancelAsync(owner, sold.Id, true, "مرة أخرى");
        Assert.False(again.Succeeded);
        Assert.Equal("already_cancelled", again.Code);

        // اشتراك منتهي: لا يُردّ عنه شيء ويُلغى بلا ردّ.
        var old = (await subs.SellAsync(owner, new SellSubscriptionRequest
        {
            CustomerName = "قديم", Phone = "01000000009", PackageId = pkg.Id, StartDate = "2026-06-01", Trips = 40, Price = 4000m
        })).Value!;
        var expiredPreview = subs.RefundPreview(await db.Subscriptions.AsNoTracking().FirstAsync(s => s.Id == old.Id));
        Assert.True(expiredPreview.Expired);
        Assert.Equal(0m, expiredPreview.Amount);
        var stopped = await subs.CancelAsync(owner, old.Id, true, "منتهٍ");
        Assert.True(stopped.Succeeded, stopped.Error);
        Assert.Equal("cancelled", stopped.Value!.Status);
        Assert.Equal(0m, stopped.Value.RefundAmount);
        // لا حركة «خارج» ثانية للاشتراك المنتهي: يبقى الاسترداد الأول وحده.
        Assert.Equal(1, await db.TreasuryTransactions.CountAsync(t => t.Direction == LedgerDirection.Out));
    }
}
