using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>إعدادات البرنامج: الحفظ والقراءة وإيقاف البيع.</summary>
public class SettingsTests
{
    [Fact(DisplayName = "الإعدادات تُحفظ وتُقرأ، وإيقاف البيع يعمل ويُرفع")]
    public async Task Settings_RoundTrip_And_SalesHold()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var svc = new SettingsService(db);

        Assert.False(await svc.IsSalesHoldAsync());
        Assert.Equal("كود باص", await svc.GetAsync(SettingsService.CompanyName, SettingsService.DefaultCompanyName));

        await svc.SetAsync(SettingsService.CompanyName, "شركة النقل الجماعي");
        await svc.SetAsync(SettingsService.CompanyPhone, "01000000000");
        await svc.SetAsync(SettingsService.SalesHold, "1");

        Assert.Equal("شركة النقل الجماعي", await svc.GetAsync(SettingsService.CompanyName, "—"));
        var brand = await svc.BrandAsync();
        Assert.Equal("شركة النقل الجماعي", brand.Company);
        Assert.Equal("01000000000", brand.Phone);
        Assert.True(await svc.IsSalesHoldAsync());

        await svc.SetAsync(SettingsService.SalesHold, "0");
        Assert.False(await svc.IsSalesHoldAsync());
    }
}
