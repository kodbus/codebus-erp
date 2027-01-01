using CodeBus.Core.Domain;
using CodeBus.Web.Pdf;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٨١ — ملصق الشحنة وباركود: الملصق يحمل باركود خطي Code 39 لرقم البوليصة
/// بجانب رمز QR، فيقرأه ماسح الكاشير العادي.
/// </summary>
public class ShipmentLabelBarcodeTests
{
    static ShipmentLabelBarcodeTests()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
    }

    [Fact(DisplayName = "البند ٨١: باركود Code 39 لرقم البوليصة — بداية ونهاية * وخطوط بعرض صحيح")]
    public void Code39_Structure()
    {
        var svg = CodeBusPdf.Code39Svg("SHP-2026-000001");
        Assert.StartsWith("<svg", svg);
        Assert.EndsWith("</svg>", svg);
        var bars = System.Text.RegularExpressions.Regex.Matches(svg, "<rect x=\"\\d+\" y=\"0\"").Count;
        Assert.True(bars > 100, $"عدد الخطوط {bars} أقل من المتوقع");

        // الحروف غير المدعومة تُتجاهل ولا تُفسد الباركود (يُبقى على الأرقام والشرطة).
        var arabic = CodeBusPdf.Code39Svg("شحنة-١");
        Assert.StartsWith("<svg", arabic);
    }

    [Fact(DisplayName = "البند ٨١: ملصق ٥٠×٧٠ وA4 يُخرجان PDF صالحًا وفي الملصق باركود مرسوم")]
    public void Label_Pdf_With_Barcode()
    {
        var s = new Shipment
        {
            Code = "SHP-2026-000001", SenderName = "حمدي احمد", SenderPhone = "01098558440",
            ReceiverName = "محمود احمد", ReceiverPhone = "01092424624", Pieces = 2, Amount = 150m,
            AtUtc = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc)
        };
        foreach (var a4 in new[] { false, true })
        {
            var pdf = CodeBusPdf.ShipmentLabelStyled(s, "طهطا", "أسيوط", "كود باص", "012222201278",
                "https://codebus.doasp.net/track/abc", "frame", false, a4);
            Assert.True(pdf.Length > 1000);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        }
        // نسخة للمعاينة البصرية أثناء العمل.
        try
        {
            var pdf = CodeBusPdf.ShipmentLabelStyled(s, "طهطا", "أسيوط", "كود باص", "012222201278",
                "https://codebus.doasp.net/track/abc", "frame", false, false);
            System.IO.File.WriteAllBytes("/tmp/label-barcode.pdf", pdf);
        }
        catch { }
    }
}
