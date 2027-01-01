using CodeBus.Web.Infrastructure;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل على نطاق الجلب الافتراضي (أمر المالك ٢٨ ديسمبر: «اجلب تاريخ أمس واليوم»).
/// عطب محتمل: نطاق يوم واحد يُسقط فواتير تُسجَّل في البوابة بعد منتصف الليل.
/// </summary>
public class PetroAppRangeTests
{
    [Fact(DisplayName = "بتروآب: نطاق الجلب الافتراضي يشمل أمس واليوم")]
    public void Bills_Url_Covers_Yesterday_And_Today()
    {
        var fetcher = new PetroAppFetcher(new HttpClient());
        var url = fetcher.BillsUrl(new DateTime(2026, 12, 28));
        Assert.Contains("dates=2026/12/27-2026/12/28", url);
    }

    [Fact(DisplayName = "بتروآب: نطاق صريح يُحترم كما هو")]
    public void Bills_Url_Explicit_Range()
    {
        var fetcher = new PetroAppFetcher(new HttpClient());
        var url = fetcher.BillsUrl(new DateTime(2026, 12, 20), new DateTime(2026, 12, 26));
        Assert.Contains("dates=2026/12/20-2026/12/26", url);
    }
}
