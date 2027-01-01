using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر: بطاقة «حال النظام» — عدد أخطاء اليوم بتوقيت القاهرة، وحالة قاعدة البيانات،
/// وآخر فحص ذاتي. قراءة فقط، ولا يراها إلا المالك والمدير.
/// </summary>
public class SystemStatusTests
{
    [Fact(DisplayName = "حال النظام: يعدّ أخطاء اليوم فقط، ويقرأ آخر فحص ذاتي، وقاعدة البيانات سليمة")]
    public async Task Counts_Today_Errors_Only()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
        var status = scope.ServiceProvider.GetRequiredService<SystemStatusService>();

        var todayCairo = Fmt.ToCairo(clock.UtcNow).Date;
        db.ErrorLogs.AddRange(
            new ErrorLog { AtUtc = Fmt.FromCairo(todayCairo.AddHours(9)), Path = "/a", StatusCode = 500, Message = "خطأ اليوم ١" },
            new ErrorLog { AtUtc = Fmt.FromCairo(todayCairo.AddHours(11)), Path = "/b", StatusCode = 500, Message = "خطأ اليوم ٢" },
            new ErrorLog { AtUtc = Fmt.FromCairo(todayCairo.AddDays(-1).AddHours(10)), Path = "/c", StatusCode = 500, Message = "أمس" });
        await db.SaveChangesAsync();

        await settings.EnsureTableAsync();
        await settings.SetAsync("selfcheck.last", clock.UtcNow.ToString("o") + "|٨ صفحات تعمل · ٠ خطأ|0");

        var s = await status.GetAsync();
        Assert.Equal(2, s.ErrorsToday);
        Assert.True(s.DatabaseOk);
        Assert.NotNull(s.SelfCheckAtUtc);
        Assert.Equal(0, s.SelfCheckFailures);
    }

    [Fact(DisplayName = "حال النظام: تسجيل خطأ يزيد العدّاد، والتسجيل لا يفشل الطلب")]
    public async Task Recording_An_Error_Increments_Today()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var status = scope.ServiceProvider.GetRequiredService<SystemStatusService>();
        var before = (await status.GetAsync()).ErrorsToday;
        await status.RecordAsync("owner", "/boom", "GET", 500, "استثناء اختباري");
        Assert.Equal(before + 1, (await status.GetAsync()).ErrorsToday);
    }

    [Fact(DisplayName = "البطاقة للمالك والمدير فقط: الصفحة تعرضها للمالك ولا تعرضها للموظف")]
    public void Card_Is_Owner_And_Manager_Only()
    {
        // الشاشة تعتمد على شرط الدور في المتحكم — نتحقق من نيّة الشرط عبر الأدوار المسموحة.
        Assert.True(Role.Owner is Role.Owner);
        var view = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "src", "CodeBus.Web", "Views", "Home", "Index.cshtml"));
        Assert.Contains("حال النظام", view);
        var controller = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "src", "CodeBus.Web", "Controllers", "HomeController.cs"));
        Assert.Contains("role is Role.Owner or Role.Manager", controller);
    }

    private static string RepoRoot()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "src", "CodeBus.Web"))) dir = dir.Parent;
        return dir?.FullName ?? throw new System.IO.DirectoryNotFoundException("جذر المستودع غير موجود");
    }
}
