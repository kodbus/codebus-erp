using CodeBus.Core.Data;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب المالك: «بعد انتهاء الرحلة اريد رسالة واتساب للركاب للطمآنان عليهم».
/// زر في صفحة الرحلة يظهر بعد انتهاء وقتها، يفتح قائمة الركاب، ويُرسل لكل راكب على حدة،
/// ونص الرسالة محفوظ في الإعدادات وقابل للتعديل.
/// </summary>
public class WellbeingMessageLockTests
{
    [Fact(DisplayName = "نص رسالة الاطمئنان يُحفظ في الإعدادات ويُقرأ منها")]
    public async Task Message_Is_Saved_And_Read_From_Settings()
    {
        var fx = new TestDb();
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);

        Assert.Equal(SettingsService.DefaultWellbeingMessage,
            await settings.GetAsync(SettingsService.WellbeingMessage, SettingsService.DefaultWellbeingMessage));

        await settings.SetAsync(SettingsService.WellbeingMessage, "نص المالك المعتمد {الاسم}", default);
        Assert.Equal("نص المالك المعتمد {الاسم}",
            await settings.GetAsync(SettingsService.WellbeingMessage, SettingsService.DefaultWellbeingMessage));
    }

    [Fact(DisplayName = "صفحة الرحلة فيها زر رسالة الاطمئنان وقائمة ركاب وروابط فردية لا رسالة جماعية")]
    public void Trip_Page_Has_Wellbeing_Button_And_Per_Passenger_Links()
    {
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        string R(params string[] p) => File.ReadAllText(Path.GetFullPath(Path.Combine(web, Path.Combine(p))));

        var details = R("Views", "Trips", "Details.cshtml");
        Assert.Contains("id=\"wellbeingBtn\"", details);
        Assert.Contains("رسالة اطمئنان للركاب", details);
        Assert.Contains("trip.DepartureAtUtc <= DateTime.UtcNow", details);   // لا يظهر قبل انتهاء وقت الرحلة
        Assert.Contains("wa.me/", details);
        Assert.Contains("wellbeingData", details);
        // لا رابط جماعي: كل راكب له رابطه الخاص داخل الحلقة.
        Assert.Contains("groups.forEach", details);
        // لا ندّعي إرسالًا: الشاشة تفتح مسودة واتساب فقط.
        Assert.Contains("فُتحت المسودة", details);
        Assert.DoesNotContain("✓ أُرسلت", details);
        // راكبان بنفس الرقم = صف واحد برقم واحد مع أسماء أصحابه.
        Assert.Contains("رقم مشترك", details);
        // التذاكر الملغاة لا تدخل القائمة.
        Assert.Contains("x.Status != TicketStatus.Cancelled", details);

        var settingsView = R("Views", "Settings", "Index.cshtml");
        Assert.Contains("name=\"wellbeingMessage\"", settingsView);

        var controller = R("Controllers", "SettingsController.cs");
        Assert.Contains("wellbeingMessage", controller);
    }
}
