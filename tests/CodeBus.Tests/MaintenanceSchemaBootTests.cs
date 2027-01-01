using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل عطب النشرة ٢٨ ديسمبر (حيّ): شاشتا الوقائية والإطارات رجعتا 500 على SQL Server
/// بخطأ ٢٠٨ «Invalid object name» لأن تعريف جدوليهما وقع في فرع SQLite فلم يُنفَّذ على SQL Server.
/// القاعدة الآن: تعريف واحد للجدولين في المهيّئ يُنادى في بداية التهيئة لكل مزوّد،
/// والخدمتان تُنشئانه عند أول استخدام، وشاشتاهما تنادي ذلك قبل أي قراءة.
/// </summary>
public class MaintenanceSchemaBootTests
{
    private static string Source(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path)).Replace("\r", "");
    }

    [Fact(DisplayName = "تعريف واحد للجدولين يُنادى في بداية التهيئة، وتناديه الخدمتان والشاشتان")]
    public void One_Definition_Bootstrapped_Everywhere()
    {
        var init = Source("CodeBus.Core", "Data", "DatabaseInitializer.cs");

        // تعريف موحّد لكل مزوّد
        Assert.Contains("public static async Task EnsureFleetMaintenanceTablesAsync", init);
        Assert.Contains("IF OBJECT_ID('Tires','U') IS NULL", init);
        Assert.Contains("IF OBJECT_ID('PreventivePlans','U') IS NULL", init);
        Assert.Contains("CREATE TABLE IF NOT EXISTS \"\"Tires\"\"", init);
        Assert.Contains("CREATE TABLE IF NOT EXISTS \"\"PreventivePlans\"\"", init);

        // يُنادى في بداية التهيئة: قبل أي فرع مزوّد، أي بعد EnsureCreated مباشرة
        var bootIdx = init.IndexOf("await EnsureFleetMaintenanceTablesAsync(db, ct);", StringComparison.Ordinal);
        var createdIdx = init.IndexOf("await db.Database.EnsureCreatedAsync(ct);", StringComparison.Ordinal);
        var firstProviderBranch = init.IndexOf("if (db.Database.IsSqlServer())", StringComparison.Ordinal);
        Assert.True(createdIdx > 0 && bootIdx > createdIdx, "النداء يجب أن يأتي بعد EnsureCreated");
        Assert.True(firstProviderBranch > bootIdx, "النداء يجب أن يسبق أي فرع مزوّد حتى لا يسقط على SQL Server");

        // الخدمتان تُفوّضان إلى نفس التعريف
        var preventive = Source("CodeBus.Core", "Services", "PreventiveService.cs");
        var tires = Source("CodeBus.Core", "Services", "TireService.cs");
        foreach (var svc in new[] { preventive, tires })
        {
            Assert.Contains("public Task EnsureTableAsync", svc);
            Assert.Contains("DatabaseInitializer.EnsureFleetMaintenanceTablesAsync(_db, ct)", svc);
        }

        // الشاشتان تناديان الإنشاء قبل القراءة
        var controller = Source("CodeBus.Web", "Controllers", "FleetController.cs");
        foreach (var (action, call) in new[] { ("Preventive", "_preventive.EnsureTableAsync"), ("Tires", "_tires.EnsureTableAsync") })
        {
            var idx = controller.IndexOf("public async Task<IActionResult> " + action + "(", StringComparison.Ordinal);
            Assert.True(idx > 0, "الإجراء غير موجود: " + action);
            Assert.Contains(call, controller.Substring(idx, 400));
        }
    }
}
