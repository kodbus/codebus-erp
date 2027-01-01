using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// بعد قرار المالك ٢٥ ديسمبر صار حساب «ضريبة القيمة المضافة المستحقة» 2030 موجودًا دائمًا،
/// فالتنبيه القديم «الفاتورة لا تُرحَّل قيدًا» لم يبق له موضع: الترحيل يتم بحساب الضريبة.
/// </summary>
public class VatAccountNoticeTests
{
    [Fact(DisplayName = "حساب الضريبة 2030 موجود دائمًا، والربط اليدوي في الإعدادات يتقدّم عليه")]
    public async Task Vat_Account_Is_Always_Configured()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 14, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "VT", Name = "مكتب الضريبة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerVT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var settings = new SettingsService(db);
        var invoices = new SalesInvoiceService(db, fx.Clock, new AuditService(db, fx.Clock), settings);

        // الحساب القياسي موجود في الدليل من أول تشغيل، فلا تنبيه ولا فاتورة بلا ترحيل.
        Assert.True(await invoices.VatAccountConfiguredAsync());
        Assert.Equal("2030", await invoices.VatAccountCodeAsync());

        // وربط الإعدادات اليدوي يتقدّم على الحساب القياسي.
        db.Accounts.Add(new Account { Code = "2200", Name = "ضريبة قيمة مضافة (فرعي)", Type = "liab", Nature = "cr" });
        await db.SaveChangesAsync();
        await settings.SetAsync(SettingsService.MapVat, "2200", default);
        Assert.Equal("2200", await invoices.VatAccountCodeAsync());
    }
}
