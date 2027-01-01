using CodeBus.Core.Domain;
using CodeBus.Web.Pdf;
using Xunit;

namespace CodeBus.Tests;

/// <summary>بوليصة الشحن PDF (البند ٣٥): تُولَّد كملف PDF صالح للمشاركة على واتساب كملف وحده.</summary>
public class ShipmentPdfTests
{
    [Fact(DisplayName = "بوليصة الشحن تُخرج ملف PDF صالح بترويسة %PDF")]
    public void Shipment_slip_is_a_valid_pdf()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var s = new Shipment
        {
            Id = 1, Code = "SHP-20261225-0001", SenderName = "حمدي احمد", SenderPhone = "01098558440",
            ReceiverName = "كريم حمدي", ReceiverPhone = "01022422986", Pieces = 2, Amount = 150m,
            IsPaid = true, AtUtc = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc), OfficeId = 1
        };
        var bytes = CodeBusPdf.ShipmentSlip(s, "طهطا", "رمسيس", "كود باص", "01222281278");
        Assert.NotNull(bytes);
        Assert.True(bytes.Length > 800);
        Assert.Equal("%PDF"u8.ToArray(), bytes.Take(4).ToArray());
    }
}
