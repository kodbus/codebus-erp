using System.Text.RegularExpressions;
using CodeBus.Core.Domain;
using CodeBus.Web.Pdf;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل طول التذكرة (طلب المالك ٢٦ ديسمبر): التذكرة تُطبع على رول ٨٠ مم بطول ~١١ سم.
/// الاختبار يقيس ارتفاع الصفحة من ملف PDF نفسه ويفشل إن تجاوز ١٢ سم — حتى لا يعود الطول بلا انتباه.
/// </summary>
public class PdfTicketHeightTests
{
    private static Ticket SampleTicket() => new()
    {
        Id = 1,
        TicketNumber = "T-20261226-ABCDEF12",
        TripId = 1,
        SeatNumber = 12,
        PassengerName = "محمود الكودي",
        PassengerPhone = "01092424624",
        Price = 370m,
        Discount = 20m,
        PaidAmount = 350m,
        PaidCash = 350m,
        Status = TicketStatus.Issued,
        IssuedAtUtc = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc),
        OfficeId = 1
    };

    private static Trip SampleTrip() => new()
    {
        Id = 1,
        Code = "T-1",
        LineName = "طهطا - رمسيس",
        OriginCity = "طهطا",
        DestinationCity = "رمسيس",
        DepartureAtUtc = new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc),
        BusNumber = "2616",
        SeatCapacity = 50,
        TicketPrice = 370m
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

    [Fact(DisplayName = "طول التذكرة المطبوعة لا يتجاوز ١٢ سم، ولا يقلّ عن ٨ سم (بيانات كاملة لا تختفي)")]
    public void Ticket_pdf_height_stays_within_12cm()
    {
        CodeBusPdf.Initialize(WebRoot());
        var pdf = CodeBusPdf.Ticket(SampleTicket(), SampleTrip(), "كود باص", "01222201278",
            "موقف طهطا", "https://maps.google.com/?q=26.7,31.5");
        Assert.True(pdf.Length > 1000, "ملف الـPDF فارغ");
        // لأخذ معاينة يدوية: PDF_OUT=/downloads/ticket-80mm.pdf
        var outPath = Environment.GetEnvironmentVariable("PDF_OUT");
        if (!string.IsNullOrWhiteSpace(outPath)) File.WriteAllBytes(outPath!, pdf);

        var text = System.Text.Encoding.ASCII.GetString(pdf);
        var m = Regex.Match(text, @"/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]");
        Assert.True(m.Success, "لم يُقرأ مقاس الصفحة من الـPDF");

        var widthMm = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 25.4 / 72.0;
        var heightMm = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * 25.4 / 72.0;

        Assert.InRange(widthMm, 78, 82);          // عرض رول ٨٠ مم
        Assert.True(heightMm <= 120, $"طول التذكرة {heightMm:0.0} مم تجاوز ١٢٠ مم");
        Assert.True(heightMm >= 80, $"طول التذكرة {heightMm:0.0} مم أقل من المتوقع — قد تكون البيانات اختفت");
    }
}
