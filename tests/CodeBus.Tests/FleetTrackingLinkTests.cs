using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل شاشة «ربط التتبع GPS» في الأسطول (٢٧ ديسمبر): صارت تربط الجهاز بنفس محرّك /ETrack
/// بدل «رابط API + مفتاح» الذي لم يكن له قارئ.
/// </summary>
public class FleetTrackingLinkTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "شاشة ربط التتبع تربط بالـIMEI وdeviceid وعدّاد البداية، وتزامن من نفس المحرّك")]
    public void Tracking_Screen_Uses_Etrack_Engine()
    {
        var view = Read("Views", "Fleet", "Tracking.cshtml");
        Assert.Contains("asp-action=\"LinkTracking\"", view);
        Assert.Contains("asp-action=\"SyncTracking\"", view);
        Assert.Contains("name=\"imei\"", view);
        Assert.Contains("name=\"portalDeviceId\"", view);
        Assert.Contains("name=\"startOdometerKm\"", view);
        Assert.Contains("مربوط", view);
        Assert.Contains("لا يوجد جهاز مسجّل عند المزوّد", view);   // نصّ واضح بدل «غير مربوط» الغامضة
        // العدّاد يُقرأ من جدول الأجهزة لا من الحقل القديم
        Assert.Contains("devicesByBus.TryGetValue(b.Number", view);
        Assert.DoesNotContain("Model.Count(b => !string.IsNullOrWhiteSpace(b.TrackingProviderId))", view);

        var ctl = Read("Controllers", "FleetController.cs");
        Assert.Contains("public async Task<IActionResult> LinkTracking(", ctl);
        Assert.Contains("public async Task<IActionResult> SyncTracking(", ctl);
        Assert.Contains("_etrack.LinkAsync(", ctl);
        Assert.Contains("_etrack.SyncAsync(", ctl);
        // لا يُحذف أي شيء من الشاشة القديمة
        Assert.Contains("SaveTracking", ctl);
    }
}
