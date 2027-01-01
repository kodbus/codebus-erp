using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٣٧ — عروض الأسعار: عرض لا يمسّ الخزينة، برقم متسلسل وصلاحية،
/// ويُحوَّل مرة واحدة إلى فاتورة ضريبية بنفس السطور.
/// </summary>
public class QuoteTests
{
    [Fact(DisplayName = "عرض سعر: ترقيم وصلاحية وإجمالي، ثم تحويل إلى فاتورة مرة واحدة")]
    public async Task Quote_Issues_And_Converts_To_Invoice_Once()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "QT", Name = "مكتب العروض", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerQT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerQT", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        var invoices = new SalesInvoiceService(db, fx.Clock, audit, settings);
        var quotes = new QuoteService(db, fx.Clock, audit, invoices);

        var created = await quotes.CreateAsync(actor, office.Id, "شركة المدارس", "01000000123",
            new List<QuoteService.QuoteLineInput>
            {
                new() { Description = "رحلة مدرسية", Quantity = 2, UnitPrice = 1000m },
                new() { Description = "انتظار", Quantity = 3, UnitPrice = 100m, Discount = 50m }
            }, 14m, "2027-01-05", "عرض تجريبي");
        Assert.True(created.Succeeded, created.Error);
        var q = created.Value!;
        Assert.Equal("QT-2026-0001", q.Number);
        Assert.Equal(2250m, q.SubTotal);       // ٢٠٠٠ + (٣٠٠ − ٥٠)
        Assert.Equal(315m, q.TaxTotal);        // ١٤٪
        Assert.Equal(2565m, q.GrandTotal);
        Assert.Equal(new DateTime(2027, 1, 5), q.ValidUntil);
        Assert.Equal("open", q.Status);

        // لا حركة خزينة من العرض
        Assert.Equal(0, await db.TreasuryTransactions.CountAsync());

        var conv = await quotes.ConvertAsync(actor, q.Id);
        Assert.True(conv.Succeeded, conv.Error);
        Assert.StartsWith("INV-2026-", conv.Value!.Number);
        Assert.Equal(2565m, conv.Value.GrandTotal);
        var after = await db.Quotes.FirstAsync(x => x.Id == q.Id);
        Assert.Equal("converted", after.Status);
        Assert.Equal(conv.Value.Id, after.InvoiceId);

        // لا تحويل ثانٍ ولا إلغاء بعد التحويل
        Assert.False((await quotes.ConvertAsync(actor, q.Id)).Succeeded);
        Assert.False((await quotes.CancelAsync(actor, q.Id, "سبب")).Succeeded);

        var list = await quotes.ListAsync(actor);
        Assert.Single(list);
    }
}
