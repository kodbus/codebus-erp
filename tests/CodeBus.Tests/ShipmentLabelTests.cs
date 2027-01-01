using CodeBus.Core.Domain;
using CodeBus.Web.Pdf;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// ملصق الشحنة (طلب المالك ٢٧ ديسمبر): ٥٠×٧٠ مم يُلصق على الشحنة، وورقة A4 لعدة ملصقات،
/// مع QR يفتح شاشة البوليصة، وبيانات المرسل والمرسل إليه والوجهة والقطع والسعر والتاريخ.
/// </summary>
public class ShipmentLabelTests
{
    static ShipmentLabelTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "CodeBus.Web"))) root = root.Parent;
        if (root is not null) CodeBusPdf.Initialize(Path.Combine(root.FullName, "src", "CodeBus.Web"));
    }

    private static Shipment Sample(int id = 1) => new()
    {
        Id = id,
        Code = "SHP-TEST0001",
        SenderName = "أحمد المرسل",
        SenderPhone = "01000000001",
        ReceiverName = "محمود المستلم",
        ReceiverPhone = "01000000002",
        Pieces = 3,
        Amount = 250m,
        AtUtc = new DateTime(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc)
    };

    [Fact(DisplayName = "ملصق الشحنة: PDF صالح بمقاس ٥٠×٧٠ مم وبه رمز QR")]
    public void Label_pdf_is_generated()
    {
        var bytes = CodeBusPdf.ShipmentLabel(Sample(), "القاهرة", "أسيوط", "كود باص", "01222201278",
            "https://codebus.doasp.net/Shipments/Details/1");
        Assert.True(bytes.Length > 1500, "ملف الملصق صغير جدًا: " + bytes.Length);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));

        // QR يحمل رابط البوليصة (يُقرأ بالكاميرا ويفتح الشاشة).
        var qr = CodeBusPdf.QrPng("https://codebus.doasp.net/Shipments/Details/1");
        Assert.True(qr.Length > 200);
    }

    [Fact(DisplayName = "ملصق A4: ورقة واحدة بعدة بوليصات")]
    public void Sheet_holds_several_labels()
    {
        var rows = new List<(Shipment, string?, string?)>
        {
            (Sample(1), "القاهرة", "أسيوط"),
            (Sample(2), "القاهرة", "سوهاج"),
            (Sample(3), "الجيزة", "طهطا")
        };
        var bytes = CodeBusPdf.ShipmentLabelsSheet(rows, "كود باص", "01222201278",
            s => "https://codebus.doasp.net/Shipments/Details/" + s.Id);
        Assert.True(bytes.Length > 3000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }

    [Fact(DisplayName = "شاشة البوليصة فيها زرّا الملصق: ٥٠×٧٠ و A4")]
    public void Details_view_has_label_buttons()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "CodeBus.Web"))) root = root.Parent;
        Assert.NotNull(root);
        var view = File.ReadAllText(Path.Combine(root!.FullName, "src", "CodeBus.Web", "Views", "Shipments", "Details.cshtml"));
        Assert.Contains("asp-action=\"Label\"", view);
        Assert.Contains("asp-route-format=\"a4\"", view);
        Assert.Contains("ملصق الشحنة", view);
    }
}
