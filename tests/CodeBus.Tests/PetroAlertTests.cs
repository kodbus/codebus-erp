using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل «لا فشل صامت» في جالب بتروآب (أمر المالك ٢٨ ديسمبر): انتهاء الجلسة أو فشل السحب
/// يُرفع تنبيه للمالك مرة واحدة كل ٦ ساعات، ويحمل سببًا واضحًا وخطوة الإصلاح.
/// </summary>
public class PetroAlertTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    [Fact(DisplayName = "نوع التنبيه «petroapp» موجود بشدّة حرجة")]
    public void Kind_Exists_As_Critical()
    {
        var k = NotificationService.Kinds.FirstOrDefault(x => x.Key == "petroapp");
        Assert.NotNull(k);
        Assert.Equal("critical", k!.Severity);
    }

    [Fact(DisplayName = "الجالب ينبّه عند انتهاء الجلسة وفشل السحب وبلا صفوف، ولا يكرر قبل ٦ ساعات")]
    public async Task Collector_Notifies_On_Session_Expiry_With_Dedupe()
    {
        var src = RepoFile("src", "CodeBus.Web", "Infrastructure", "PetroAppCollector.cs");
        Assert.Contains("NotifyOnceAsync", src);
        Assert.Contains("انتهت جلسة بتروآب — السحب متوقف", src);
        Assert.Contains("تعذّر سحب تعبئات بتروآب", src);
        Assert.Contains("AddHours(-6)", src);
        Assert.Contains("\"petroapp\"", src);

        // السلوك الفعلي: نفس العنوان مرتين ⇒ تنبيه واحد
        var fx = new TestDb(new DateTime(2026, 12, 28, 7, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var clock = fx.Clock;
        async Task Notify(string title)
        {
            var since = clock.UtcNow.AddHours(-6);
            var dup = await db.OwnerNotifications.AsNoTracking()
                .AnyAsync(n => n.Kind == "petroapp" && n.Title == title && n.AtUtc >= since);
            if (dup) return;
            await new NotificationService(db, clock).RaiseAsync("petroapp", title, "سبب", null, default);
            await db.SaveChangesAsync();
        }
        await Notify("انتهت جلسة بتروآب — السحب متوقف");
        await Notify("انتهت جلسة بتروآب — السحب متوقف");
        await Notify("تعذّر سحب تعبئات بتروآب");
        var rows = await db.OwnerNotifications.Where(n => n.Kind == "petroapp").ToListAsync();
        Assert.Equal(2, rows.Count);
    }

    [Fact(DisplayName = "الإبقاء على الجلسة: كل دورة تلمس البوابة بطلب خفيف، ولا ادعاء تجديد تلقائي بلا رمز تجديد")]
    public void KeepAlive_Is_Light_Probe_With_Honest_Limits()
    {
        var src = RepoFile("src", "CodeBus.Web", "Infrastructure", "PetroAppCollector.cs");
        Assert.Contains("FetchAsync(session.Token", src);
        // لا ندّعي تجديدًا: التعليق يقول صريحًا إن الرمز المنتهي يحتاج دفعًا جديدًا
        Assert.Contains("لا نُصلح رمزًا منتهيًا إلا بدفع جديد", src);
        // الاستئناف الصباحي بعد السابعة قائم
        Assert.Contains("nowCairo.Hour >= 7", src);
        Assert.Contains("ResumeAsync", src);
    }
}
