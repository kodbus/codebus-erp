using CodeBus.Core.Data;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٣٥ — قوالب رسائل واتساب: تُحفظ في الإعدادات وتُقرأ كما هي، ولها افتراضي غير فارغ
/// يحمل الخانات التي تُملأ تلقائيًا.
/// </summary>
public class MessageTemplateTests
{
    [Fact(DisplayName = "قوالب الرسائل: الافتراضي يحمل الخانات، والحفظ يُقرأ كما هو")]
    public async Task Templates_Default_And_Roundtrip()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);

        var t = await settings.GetAsync(SettingsService.MsgTemplateTicket, SettingsService.DefaultTicketTemplate);
        Assert.Contains("{الاسم}", t);
        Assert.Contains("{الرحلة}", t);
        var i = await settings.GetAsync(SettingsService.MsgTemplateInvoice, SettingsService.DefaultInvoiceTemplate);
        Assert.Contains("{الفاتورة}", i);
        Assert.Contains("{المبلغ}", i);

        var custom = "مرحبًا {الاسم}\nفاتورتك {الفاتورة} بمبلغ {المبلغ}";
        await settings.SetAsync(SettingsService.MsgTemplateInvoice, custom);
        var back = await settings.GetAsync(SettingsService.MsgTemplateInvoice, SettingsService.DefaultInvoiceTemplate);
        Assert.Equal(custom, back);
    }
}
