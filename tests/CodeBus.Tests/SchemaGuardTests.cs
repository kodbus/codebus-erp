using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حارس المخطط العام (أمر main ٢٥ ديسمبر): يقارن كل كيان في النموذج بأعمدة الجدول الفعلي،
/// ويفشل باسم الجدول والعمود الناقص. سبب وجوده: ثلاثة أعطال 500 في يوم واحد من عمود في النموذج
/// بلا ترقية على قاعدة قائمة.
/// </summary>
public class SchemaGuardTests
{
    [Fact(DisplayName = "المخطط بعد الترقية متوافق تمامًا: لا عمود ناقص في أي كيان")]
    public async Task Schema_Is_Complete_After_Initialization()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var missing = await SchemaGuard.MissingColumnsAsync(db);
        Assert.True(missing.Count == 0, SchemaGuard.Describe(missing));
    }

    [Fact(DisplayName = "الحارس يكتشف العمود الناقص ويسمّي الجدول والعمود، ثم يزول بعد الترقية")]
    public async Task Guard_Names_Missing_Column()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        // نحاكي قاعدة الحيّة: عمود في النموذج غير موجود في الجدول.
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Shipments\" DROP COLUMN \"TrackToken\";");
        var missing = await SchemaGuard.MissingColumnsAsync(db);
        Assert.Contains(missing, m => m.Table == "Shipments" && m.Column == "TrackToken");
        Assert.Contains("Shipments.TrackToken", SchemaGuard.Describe(missing));

        await DatabaseInitializer.InitializeAsync(db);
        var after = await SchemaGuard.MissingColumnsAsync(db);
        Assert.DoesNotContain(after, m => m.Table == "Shipments" && m.Column == "TrackToken");
    }
}

/// <summary>
/// قفل على عطل /Payroll/Deductions (500): جدول جديد لم يُنشأ عند التشغيل. الاختبار يحذف الجدول
/// ثم يشغّل الترقية ويتأكد أنه عاد وأن الحارس لا يشتكي.
/// </summary>
public class DeductionsTableTests
{
    [Fact(DisplayName = "جدول الخصومات يُنشأ عند التشغيل ولو حُذف من قاعدة قائمة")]
    public async Task Deductions_Table_Recreated_At_Startup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS \"EmployeeDeductions\";");
        var missing = await SchemaGuard.MissingColumnsAsync(db);
        Assert.Contains(missing, m => m.Table == "EmployeeDeductions");

        await DatabaseInitializer.InitializeAsync(db);
        var after = await SchemaGuard.MissingColumnsAsync(db);
        Assert.DoesNotContain(after, m => m.Table == "EmployeeDeductions");
        Assert.NotNull(await db.EmployeeDeductions.AsNoTracking().ToListAsync());
    }
}
