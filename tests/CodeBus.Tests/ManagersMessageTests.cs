using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٣٠ ديسمبر — «رسالة للمديرين»: النص محفوظ في الإعدادات، وله نص افتراضي،
/// ويُقرأ كما حُفظ بلا تغيير (لا إرسال تلقائي في أي مسار).
/// </summary>
public class ManagersMessageTests
{
    [Fact(DisplayName = "رسالة المديرين: نص افتراضي موجود، ويُحفظ النص المخصص ويُقرأ كما هو")]
    public async Task Message_Saved_And_Read()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);

        Assert.False(string.IsNullOrWhiteSpace(SettingsService.DefaultManagersMessage));
        Assert.Contains("بتروآب", SettingsService.DefaultManagersMessage);

        var def = await settings.GetAsync(SettingsService.ManagersMessage, SettingsService.DefaultManagersMessage);
        Assert.Equal(SettingsService.DefaultManagersMessage, def);

        const string custom = "السلام عليكم — رصيد بتروآب ١٨٥٠٠ جنيه، برجاء الشحن اليوم.";
        await settings.SetAsync(SettingsService.ManagersMessage, custom);
        var read = await settings.GetAsync(SettingsService.ManagersMessage, SettingsService.DefaultManagersMessage);
        Assert.Equal(custom, read);
    }
}
