using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تقرير المشتريات (فواتير المدة + الرصيد كل الفترات) وتقرير الاشتراكات (المبيع والحالات والاستخدام).</summary>
public class PurchasesSubscriptionsReportTests
{
    [Fact(DisplayName = "المشتريات: فواتير المدة تُجمع، والملغاة تُستثنى، والرصيد = كل الفواتير − كل المدفوعات")]
    public async Task Purchases_PeriodAndBalance()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Suppliers.Add(new Supplier { Name = "بتروآب", IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();
        var sid = db.Suppliers.Select(s => s.Id).First();

        var today = Fmt.ToCairo(now).Date;
        db.PurchaseInvoices.AddRange(
            new PurchaseInvoice { SupplierId = sid, Number = "P1", Date = today.ToString("yyyy-MM-dd"), Total = 1000m, Posted = true, OfficeId = office.Id, CreatedAtUtc = now, CreatedByUserId = owner.Id },
            new PurchaseInvoice { SupplierId = sid, Number = "P2", Date = today.AddMonths(-2).ToString("yyyy-MM-dd"), Total = 500m, Posted = true, OfficeId = office.Id, CreatedAtUtc = now, CreatedByUserId = owner.Id },
            new PurchaseInvoice { SupplierId = sid, Number = "P3", Date = today.ToString("yyyy-MM-dd"), Total = 999m, Posted = true, Cancelled = true, OfficeId = office.Id, CreatedAtUtc = now, CreatedByUserId = owner.Id });
        db.SupplierPayments.AddRange(
            new SupplierPayment { SupplierId = sid, Amount = 300m, Date = today.ToString("yyyy-MM-dd"), OfficeId = office.Id, CreatedAtUtc = now, CreatedByUserId = owner.Id },
            new SupplierPayment { SupplierId = sid, Amount = 200m, Date = today.AddMonths(-3).ToString("yyyy-MM-dd"), OfficeId = office.Id, CreatedAtUtc = now, CreatedByUserId = owner.Id });
        await db.SaveChangesAsync();

        var svc = new EntityReportService(db, new SettingsService(db));
        var rows = await svc.PurchasesAsync(new DateTime(today.Year, today.Month, 1), today);
        var row = Assert.Single(rows);
        Assert.Equal("بتروآب", row.Name);
        Assert.Equal(1, row.Invoices);              // الملغاة لا تُحسب
        Assert.Equal(1000m, row.Invoiced);
        Assert.Equal(300m, row.PaidInPeriod);       // مدفوعة الشهر الماضي خارج المدة
        Assert.Equal(1000m, row.Balance);           // (1000 + 500) − (300 + 200)
    }

    [Fact(DisplayName = "الاشتراكات: المبيع في المدة، والحالات الآن، والرحلات المستخدمة")]
    public async Task Subscriptions_CountsAndUsage()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var today = Fmt.ToCairo(DateTime.UtcNow).Date;   // التقرير يقارن باليوم الحقيقي

        db.Subscriptions.AddRange(
            new Subscription { OfficeId = office.Id, CustomerName = "أ", Phone = "0100", Months = 1, Price = 500m, Trips = 10, Used = 3,
                StartDate = today.AddDays(-2), EndDate = today.AddDays(20), Status = "active", CreatedAtUtc = now, UserId = owner.Id },
            new Subscription { OfficeId = office.Id, CustomerName = "ب", Phone = "0101", Months = 1, Price = 700m, Trips = 5, Used = 5,
                StartDate = today.AddDays(-5), EndDate = today.AddDays(3), Status = "active", CreatedAtUtc = now, UserId = owner.Id },
            new Subscription { OfficeId = office.Id, CustomerName = "ج", Phone = "0102", Months = 1, Price = 400m, Trips = 4, Used = 1,
                StartDate = today.AddDays(-40), EndDate = today.AddDays(-10), Status = "active", CreatedAtUtc = now.AddMonths(-1), UserId = owner.Id },
            new Subscription { OfficeId = office.Id, CustomerName = "د", Phone = "0103", Months = 1, Price = 600m, Trips = 6, Used = 0,
                StartDate = today, EndDate = today.AddDays(30), Status = "cancelled", RefundAmount = 300m, CreatedAtUtc = now, UserId = owner.Id });
        await db.SaveChangesAsync();

        var svc = new EntityReportService(db, new SettingsService(db));
        var rows = await svc.SubscriptionsAsync(new DateTime(today.Year, today.Month, 1), today);
        var row = Assert.Single(rows);
        Assert.Equal(3, row.Sold);            // الثلاثة المبيعون هذا الشهر
        Assert.Equal(1800m, row.Revenue);     // 500+700+600
        Assert.Equal(2, row.Active);          // النشطان غير المنتهيين
        Assert.Equal(1, row.ExpiringSoon);    // ب ينتهي بعد ٣ أيام
        Assert.Equal(1, row.Expired);         // ج انتهى
        Assert.Equal(1, row.Exhausted);       // ب استنفد رحلاته
        Assert.Equal(1, row.Cancelled);
        Assert.Equal(300m, row.Refunded);
        Assert.Equal(25, row.TripsTotal);
        Assert.Equal(9, row.TripsUsed);
    }
}
