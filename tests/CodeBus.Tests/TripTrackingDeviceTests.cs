using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل «تتبع الحافلة» (أمر المالك ٢٧ ديسمبر): الموقع من جهاز التتبّع المربوط بالحافلة أولًا،
/// ومشاركة الهاتف تبقى خيارًا ثانيًا. والجهاز الصامت يُعلَن صامتًا بلا موقع حيّ.
/// </summary>
public class TripTrackingDeviceTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "شاشة تتبع الحافلة تقرأ الجهاز المربوط أولًا، وتُبقي مشاركة الهاتف ثانيًا")]
    public void Tracking_Screen_Prefers_Device()
    {
        var view = Read("Views", "Tracking", "Index.cshtml");
        Assert.Contains("موقع الحافلة من جهاز التتبّع", view);
        // الصامت لا يُعرض حيًّا. الصياغة تطوّرت إلى «آخر موقع معروف — الجهاز صامت — آخر إشارة …».
        Assert.Contains("آخر موقع معروف", view);
        Assert.Contains("مشاركة الموقع من هذا الهاتف", view);              // الخيار الثاني باقٍ
        var deviceCard = view.IndexOf("موقع الحافلة من جهاز التتبّع", StringComparison.Ordinal);
        var phoneCard = view.IndexOf("مشاركة الموقع من هذا الهاتف", StringComparison.Ordinal);
        Assert.True(deviceCard > 0 && phoneCard > deviceCard, "بطاقة الجهاز يجب أن تسبق بطاقة الهاتف");

        var ctl = Read("Controllers", "TrackingController.cs");
        Assert.Contains("_etrack.DevicesAsync", ctl);
        Assert.Contains("DeviceState", ctl);
        var vm = Read("Models", "ViewModels.cs");
        Assert.Contains("DeviceMapUrl", vm);
    }
}
