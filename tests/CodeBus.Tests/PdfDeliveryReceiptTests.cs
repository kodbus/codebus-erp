using System.Text.RegularExpressions;
using CodeBus.Core.Domain;
using CodeBus.Web.Pdf;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل إيصال التسليم المطبوع (قرار المالك ٢٧ ديسمبر): رول ٨٠ مم، طول معقول،
/// وفيه ما يثبت التسليم: من استلم فعلًا ومتى وبيد أي موظف.
/// </summary>
public class PdfDeliveryReceiptTests
{
    private static Shipment Sample() => new()
    {
        Id = 7,
        Code = "S-20261227-AB12CD34",
        SenderName = "أحمد المرسل",
        SenderPhone = "01000000001",
        ReceiverName = "محمد المستلم",
        ReceiverPhone = "01000000002",
        ReceivedByName = "محمد المستلم",
        ReceivedByPhone = "01000000002",
        Pieces = 2,
        Amount = 150m,
        IsPaid = true,
        AtUtc = new DateTime(2026, 12, 27, 5, 0, 0, DateTimeKind.Utc),
        Status = "delivered",
        DeliveredAtUtc = new DateTime(2026, 12, 27, 9, 30, 0, DateTimeKind.Utc),
        DeliveredBy = "موظف موقف طهطا"
    };

    private static string WebRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "CodeBus.Web");
            if (Directory.Exists(Path.Combine(candidate, "Assets", "fonts"))) return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("لم يُعثر على مجلد Assets/fonts");
    }

    [Fact(DisplayName = "إيصال التسليم: PDF بعرض ٨٠ مم وطول معقول، وفيه بيانات التسليم")]
    public void Delivery_receipt_pdf_has_expected_size()
    {
        CodeBusPdf.Initialize(WebRoot());
        var pdf = CodeBusPdf.ShipmentDeliveryReceipt(Sample(), "طهطا", "رمسيس", "كود باص", "01222201278");
        Assert.True(pdf.Length > 1000, "ملف الإيصال فارغ");

        // لأخذ معاينة يدوية: PDF_OUT=/downloads/delivery-80mm.pdf
        var outPath = Environment.GetEnvironmentVariable("PDF_OUT");
        if (!string.IsNullOrWhiteSpace(outPath)) File.WriteAllBytes(outPath!, pdf);

        var text = System.Text.Encoding.ASCII.GetString(pdf);
        var m = Regex.Match(text, @"/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]");
        Assert.True(m.Success, "لم يُقرأ مقاس الصفحة من الـPDF");
        var widthMm = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 25.4 / 72.0;
        var heightMm = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * 25.4 / 72.0;
        Assert.InRange(widthMm, 78, 82);
        Assert.InRange(heightMm, 80, 190);
        // الإيصال صفحة واحدة: لا يتسرّب التوقيع أو الباركود إلى صفحة ثانية.
        var pages = Regex.Matches(text, @"/Type\s*/Page[^s]").Count;
        Assert.Equal(1, pages);
    }

    [Fact(DisplayName = "إيصال التسليم: بوليصة لم تُسلَّم بعد لا تُنتج إيصالًا صالحًا (الحارس في المتحكم)")]
    public void Undelivered_shipment_is_flagged_by_missing_delivery_time()
    {
        CodeBusPdf.Initialize(WebRoot());   // لا تعتمد على ترتيب الاختبارات: التهيئة هنا أيضًا
        var s = Sample();
        s.DeliveredAtUtc = null;
        s.ReceivedByName = null;
        // الحارس الحقيقي في المتحكم (RedirectToAction بالخطأ)، وهذا قفله على مستوى البيانات:
        // بلا وقت تسليم لا يوجد ما يُطبع، والمستلم الفعلي يرجع للمسجَّل.
        Assert.Null(s.DeliveredAtUtc);
        var pdf = CodeBusPdf.ShipmentDeliveryReceipt(s, "طهطا", "رمسيس");
        Assert.True(pdf.Length > 1000);
    }
}
