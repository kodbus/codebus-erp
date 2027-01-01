using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الفاتورة الضريبية (٢٧ ديسمبر): رقم متسلسل لا يتكرر، وبيانات الشركة والعميل والبنود
/// والضريبة القابلة للضبط، ونسختا الطباعة A4 و٨٠ ملم من نفس البيانات.
/// </summary>
public class InvoicePrintTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "الفاتورة الضريبية: رقم متسلسل، ضريبة قابلة للضبط، وإجمالي صحيح")]
    public async Task Invoice_Serial_Tax_And_Total()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 19, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "INV", Name = "مكتب الفواتير", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerINV", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerINV", Role.Owner, "اختبار", office.Id);
        var settings = new SettingsService(db);
        var audit = new AuditService(db, fx.Clock);
        var svc = new SalesInvoiceService(db, fx.Clock, audit, settings);

        var lines = new[] { new SalesInvoiceService.LineInput { Description = "تذكرة سفر", Quantity = 2, UnitPrice = 100m } };
        var first = await svc.CreateAsync(actor, office.Id, "شركة النيل", "200-111-222", "01000000000", lines, 14m, null, null, null);
        var second = await svc.CreateAsync(actor, office.Id, "شركة النيل", null, null, lines, 14m, null, null, null);
        Assert.True(first.Succeeded, first.Error);
        Assert.True(second.Succeeded, second.Error);

        var year = Fmt.ToCairo(fx.Clock.UtcNow).Year;
        Assert.Equal($"INV-{year}-0001", first.Value!.Number);
        Assert.Equal($"INV-{year}-0002", second.Value!.Number);
        Assert.Equal(200m, first.Value.SubTotal);
        Assert.Equal(28m, first.Value.TaxTotal);
        Assert.Equal(228m, first.Value.GrandTotal);

        // النسبة تُقرأ من الإعدادات عندما لا تُمرَّر
        await settings.SetAsync(SalesInvoiceService.VatPercentKey, "5", CancellationToken.None);
        Assert.Equal(5m, await svc.DefaultTaxPercentAsync(CancellationToken.None));
    }

    [Fact(DisplayName = "نسختا الطباعة A4 و٨٠ ملم تعرضان بيانات الشركة والعميل والضريبة والإجمالي")]
    public void Print_Has_A4_And_80mm()
    {
        var a4 = Read("Views", "Invoices", "Print.cshtml");
        Assert.Contains("فاتورة بيع ضريبية", a4);
        Assert.Contains("CompanyTaxNumber", a4);
        Assert.Contains("ضريبة القيمة المضافة", a4);
        Assert.Contains("الإجمالي المستحق", a4);
        Assert.Contains("/Invoices/Print80/", a4);            // مخرج إلى نسخة ٨٠ ملم

        var r80 = Read("Views", "Invoices", "Print80.cshtml");
        Assert.Contains("size: 80mm auto", r80);               // مقاس الورق الحراري
        Assert.Contains("الرقم الضريبي", r80);
        Assert.Contains("ض.ق.م", r80);
        Assert.Contains("الإجمالي المستحق", r80);
        Assert.Contains("CustomerName", r80);

        var ctl = Read("Controllers", "InvoicesController.cs");
        Assert.Contains("public async Task<IActionResult> Print80(", ctl);
        Assert.Contains("SettingsService.CompanyTaxNumber", ctl);

        // المالك بلا مكتب مرتبط: نموذج الإصدار يعرض اختيار المكتب بدل officeId = 0
        var idx2 = Read("Views", "Invoices", "Index.cshtml");
        Assert.Contains("select name=\"officeId\"", idx2);
        Assert.Contains("CanChooseOffice", idx2);
        Assert.Contains("ViewData[\"CanChooseOffice\"] = actor.SeesAllOffices", ctl);

        var idx = Read("Views", "Invoices", "Index.cshtml");
        Assert.Contains("asp-action=\"Print80\"", idx);        // لا يُخفى زر الطباعة القديم
        Assert.Contains("asp-action=\"Print\"", idx);
    }

    [Fact(DisplayName = "إشعار دائن/مدين: مستند مطبوع، واختيار المكتب، وبلا أي حذف")]
    public void Note_Has_Document_Office_Picker_And_No_Delete()
    {
        var ctl = Read("Controllers", "InvoicesController.cs");
        Assert.Contains("public async Task<IActionResult> NotePrint(", ctl);
        Assert.DoesNotContain("DeleteNote", ctl);
        Assert.DoesNotContain("Remove(", ctl);

        var view = Read("Views", "Invoices", "NotePrint.cshtml");
        Assert.Contains("الفاتورة المرتبطة", view);
        Assert.Contains("السبب", view);
        Assert.Contains("ملغى — لا يُعمل به", view);
        Assert.Contains("لا يُحذف أي مستند", view);

        var idx = Read("Views", "Invoices", "Index.cshtml");
        Assert.Contains("asp-action=\"NotePrint\"", idx);
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(idx, "name=\"officeId\"").Count); // اختيار مكتب + بديل مخفي في نموذجي الفاتورة والإشعار
        Assert.Contains("يُرحَّل قيد عكسي", idx);   // الوصف القديم قال «بلا قيد» وهو غير صحيح

        var svc = Read("..", "..", "src", "CodeBus.Core", "Services", "CreditNoteService.cs");
        Assert.DoesNotContain("_db.CreditNotes.Remove", svc);
        Assert.Contains("Status = \"cancelled\"", svc);
    }

    [Fact(DisplayName = "قائمة أسعار العميل تُطبَّق كخصم ظاهر على سطور الفاتورة")]
    public async Task Customer_PriceList_Applies_As_Visible_Discount()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 20, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "PL1", Name = "مكتب قوائم الأسعار", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerPL", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var cust = new Customer { FullName = "شركة الدلتا", Phone = "01000000123", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Customers.Add(cust);
        await db.SaveChangesAsync();
        db.PriceLists.Add(new PriceList { Name = "سعر الدلتا", CustomerId = cust.Id, DiscountPercent = 10m, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();

        var actor = new Actor(user.Id, "ownerPL", Role.Owner, "اختبار", office.Id);
        var settings = new SettingsService(db);
        var svc = new SalesInvoiceService(db, fx.Clock, new AuditService(db, fx.Clock), settings);
        var lines = new[] { new SalesInvoiceService.LineInput { Description = "تذكرة", Quantity = 2, UnitPrice = 100m } };
        var res = await svc.CreateAsync(actor, office.Id, null, null, null, lines, 14m, null, null, null,
            CancellationToken.None, cust.Id, true);
        Assert.True(res.Succeeded, res.Error);
        var inv = res.Value!;
        Assert.Equal("شركة الدلتا", inv.CustomerName);      // الاسم يُجلب من سجل العميل
        Assert.Equal(cust.Id, inv.CustomerId);
        Assert.Equal(10m, inv.PriceListDiscount);
        Assert.NotNull(inv.PriceListId);
        Assert.Equal(20m, inv.Lines[0].Discount);            // ٢٠٠ × ١٠٪ ظاهرًا على السطر
        Assert.Equal(180m, inv.SubTotal);
        Assert.Equal(25.2m, inv.TaxTotal);
        Assert.Equal(205.2m, inv.GrandTotal);

        // وبإيقاف التطبيق لا يُخصم شيء
        var res2 = await svc.CreateAsync(actor, office.Id, "شركة الدلتا", null, null, lines, 14m, null, null, null,
            CancellationToken.None, cust.Id, false);
        Assert.Equal(0m, res2.Value!.PriceListDiscount);
        Assert.Equal(200m, res2.Value.SubTotal);
    }

    [Fact(DisplayName = "شاشة الفاتورة تتيح اختيار العميل وتُظهر نسبة قائمته")]
    public void Invoice_Screen_Has_Customer_Picker()
    {
        var idx = Read("Views", "Invoices", "Index.cshtml");
        Assert.Contains("name=\"customerId\"", idx);
        Assert.Contains("name=\"applyPriceList\"", idx);
        Assert.Contains("قائمة أسعاره: خصم", idx);
        var ctl = Read("Controllers", "InvoicesController.cs");
        Assert.Contains("CustomerDiscounts", ctl);
        Assert.Contains("int? customerId, bool applyPriceList", ctl);
    }

    [Fact(DisplayName = "المستندات تُرسل واتساب PDF فقط بلا أي نص")]
    public void Documents_Send_As_Pdf_Without_Text()
    {
        var ctl = Read("Controllers", "InvoicesController.cs");
        Assert.Contains("public async Task<IActionResult> NotePdf(", ctl);
        Assert.Contains("CodeBusPdf.CreditNote(", ctl);

        var idx = Read("Views", "Invoices", "Index.cshtml");
        Assert.Contains("data-doc-wa=\"/Invoices/NotePdf/", idx);
        Assert.Contains("data-inv-wa", idx);
        Assert.Contains("navigator.share({ files: [f] })", idx);

        // كتلة إرسال المستند: تشارك ملف PDF فقط — لا رابط واتساب ولا نص
        var start = idx.IndexOf("document.querySelectorAll('[data-doc-wa]')", StringComparison.Ordinal);
        var end = idx.IndexOf("document.querySelectorAll('[data-inv-wa]')", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var block = idx.Substring(start, end - start);
        Assert.DoesNotContain("wa.me", block);
        Assert.DoesNotContain("text=", block);
        Assert.Contains("application/pdf", block);
    }

    [Fact(DisplayName = "عرض السعر: PDF وواتساب ملفًا بلا نص، واختيار المكتب")]
    public void Quote_Has_Pdf_And_No_Text_Send()
    {
        var ctl = Read("Controllers", "QuotesController.cs");
        Assert.Contains("public async Task<IActionResult> Pdf(", ctl);
        Assert.Contains("CodeBusPdf.Quote(", ctl);
        Assert.Contains("ViewData[\"CanChooseOffice\"] = actor.SeesAllOffices", ctl);

        var view = Read("Views", "Quotes", "Index.cshtml");
        Assert.Contains("asp-action=\"Pdf\"", view);
        Assert.Contains("data-doc-wa=\"/Quotes/Pdf/", view);
        var start = view.IndexOf("document.querySelectorAll('[data-doc-wa]')", StringComparison.Ordinal);
        Assert.True(start > 0);
        var block = view.Substring(start, Math.Min(900, view.Length - start));
        Assert.DoesNotContain("wa.me", block);
        Assert.DoesNotContain("text=", block);
        Assert.Contains("application/pdf", block);
    }
}
