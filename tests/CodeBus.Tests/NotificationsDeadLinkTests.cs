using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل فحص ٢٩ ديسمبر: تنبيه يشير إلى رحلة محذوفة كان يعرض زرًّا يقود إلى 404.
/// الزر يبقى ظاهرًا لكن معطّلًا مع سبب، ولا يُحذف.
/// </summary>
public class NotificationsDeadLinkTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "شاشة التنبيهات: زر «فتح الرحلة» لا يقود إلى رحلة محذوفة")]
    public void Trip_Link_Is_Guarded_When_Trip_Deleted()
    {
        var ctl = Read("Controllers", "NotificationsController.cs");
        Assert.Contains("AliveTrips", ctl);
        var view = Read("Views", "Notifications", "Index.cshtml");
        Assert.Contains("AliveTrips", view);
        Assert.Contains("لم تعد موجودة", view);
        Assert.Contains("/Trips/Details/@rid", view);   // الزر لم يُحذف
    }
}
