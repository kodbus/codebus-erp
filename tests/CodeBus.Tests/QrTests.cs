using System.Text.RegularExpressions;
using CodeBus.Web.Pdf;
using SkiaSharp;
using Xunit;
using ZXing;
using ZXing.Common;

namespace CodeBus.Tests;

/// <summary>
/// قفل رمز QR في التذاكر: يُقرأ بماسح QR حقيقي، ويعيد كود التذكرة بالحرف،
/// وأي قالب تذكرة بلا QR يسقط الاختبار.
/// </summary>
public class QrTests
{
    private sealed class GraySource : LuminanceSource
    {
        private readonly byte[] _gray;
        public GraySource(byte[] gray, int width, int height) : base(width, height) => _gray = gray;
        public override byte[] Matrix => _gray;
        public override byte[] getRow(int y, byte[] row)
        {
            row ??= new byte[Width];
            Array.Copy(_gray, y * Width, row, 0, Width);
            return row;
        }
    }

    /// <summary>يقرأ QR من صورة PNG بفك ترميز حقيقي (SkiaSharp يفك الصورة وZXing يقرأ الرمز).</summary>
    private static string? DecodePng(byte[] png)
    {
        using var bitmap = SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        var gray = new byte[bitmap.Width * bitmap.Height];
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var c = bitmap.GetPixel(x, y);
                gray[y * bitmap.Width + x] = (byte)((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000);
            }

        var reader = new BarcodeReaderGeneric
        {
            Options = new DecodingOptions { PossibleFormats = new[] { BarcodeFormat.QR_CODE }, TryHarder = true }
        };
        return reader.Decode(new GraySource(gray, bitmap.Width, bitmap.Height))?.Text;
    }

    [Fact(DisplayName = "QR التذكرة يُقرأ بماسح ويعيد كود التذكرة نفسه بالحرف")]
    public void Qr_ReadByScanner_ReturnsTicketCode()
    {
        const string code = "T-20261221-0C3D973B";
        var png = CodeBusPdf.QrPng(code);
        Assert.True(png.Length > 200, "صورة QR صغيرة جدًا أو فارغة.");
        Assert.Equal(code, DecodePng(png));
    }

    [Fact(DisplayName = "قفل PDF: قالب التذكرة يحتوي QR يحمل كود التذكرة")]
    public void TicketPdfTemplate_ContainsQr()
    {
        var dir = PdfSourceDir();
        var source = File.ReadAllText(Path.Combine(dir.FullName, "CodeBusPdf.cs"));

        var start = source.IndexOf("public static byte[] Ticket(", StringComparison.Ordinal);
        Assert.True(start > 0, "لم يُعثر على قالب تذكرة PDF.");
        var end = source.IndexOf("public static byte[] Report(", start, StringComparison.Ordinal);
        var body = source[start..(end > start ? end : source.Length)];

        Assert.Contains("QrPng(ticket.TicketNumber)", body);  // الرمز يحمل كود التذكرة
        Assert.Contains(".Image(", body);                     // الرمز مرسوم داخل الـ PDF
    }

    [Fact(DisplayName = "قفل الطباعة: قالب التذكرة الحراري وقالب A4 يحتويان صورة QR")]
    public void PrintTemplates_ContainQrImage()
    {
        var root = PdfSourceDir().Parent!.FullName;   // src/CodeBus.Web
        var view = Path.Combine(root, "Views", "Tickets", "Print.cshtml");
        Assert.True(File.Exists(view), "لم يُعثر على قالب طباعة التذكرة.");
        var html = File.ReadAllText(view);
        var images = Regex.Matches(html, "/Tickets/Qr/").Count;
        Assert.True(images >= 2, "قالب الطباعة يجب أن يحمل QR في القالب الحراري وقالب A4.");
    }

    private static DirectoryInfo PdfSourceDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "CodeBus.Web", "Pdf");
            if (Directory.Exists(candidate)) return new DirectoryInfo(candidate);
            dir = dir.Parent;
        }
        throw new InvalidOperationException("لم يُعثر على مجلد قوالب PDF — لا يمكن تشغيل قفل QR.");
    }
}
