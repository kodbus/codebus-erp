using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر main ١ يناير: تقليم مجلد Drive تلقائيًا مع الاحتفاظ بآخر نسخة.
/// الاختيار دالة نقية تُختبر بلا شبكة: لا يحذف إلا ملفات .sql، ويحفظ الأحدث دائمًا.
/// </summary>
public class DrivePruneSelectionTests
{
    private static DriveBackupService.DriveFile F(int i, DateTime? created = null, string? name = null)
        => new($"id{i:000}", name ?? $"backup-2027{i:0000}.sql", 5_700_000, created ?? new DateTime(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc).AddDays(i));

    [Fact(DisplayName = "تقليم Drive: ٨٦ نسخة تُبقى ٣٠ ويُحذف ٥٦ الأقدم")]
    public void Keeps_Newest_Thirty()
    {
        var files = Enumerable.Range(1, 86).Select(i => F(i)).ToList();
        var doomed = DriveBackupService.SelectForDeletion(files, 30);
        Assert.Equal(56, doomed.Count);
        // المحذوف هو الأقدم: أول ٥٦ ملفًا (تواريخ أصغر)
        // القائمة تبقى بترتيب الأحدث→الأقدم، والمحذوف هو ذيلها: من id056 نزولًا إلى id001
        Assert.Equal("id056", doomed.First().Id);
        Assert.Equal("id001", doomed.Last().Id);
        Assert.DoesNotContain(doomed, d => d.Id == "id086");
    }

    [Fact(DisplayName = "تقليم Drive: لا حذف حين تكون النسخ ٣٠ أو أقل")]
    public void No_Delete_Under_Keep()
    {
        var files = Enumerable.Range(1, 30).Select(i => F(i)).ToList();
        Assert.Empty(DriveBackupService.SelectForDeletion(files, 30));
        Assert.Equal(16, DriveBackupService.SelectForDeletion(files, 14).Count);
        Assert.Empty(DriveBackupService.SelectForDeletion(Array.Empty<DriveBackupService.DriveFile>(), 30));
    }

    [Fact(DisplayName = "تقليم Drive: لا يمسّ غير ملفات .sql، والملف بلا تاريخ يُعدّ الأقدم")]
    public void Only_Sql_And_Undated_Is_Oldest()
    {
        var files = new List<DriveBackupService.DriveFile>
        {
            F(1, name: "صورة.png"),
            F(2, name: "codebus-delivery-20270101.zip"),
            F(3, created: null),
            F(4), F(5)
        };
        var doomed = DriveBackupService.SelectForDeletion(files, 2);
        // ملفان غير .sql لا يُحسبان أصلًا؛ يبقى ٣ ملفات .sql فتُحذف الأقدم (بلا تاريخ)
        Assert.Single(doomed);
        Assert.Equal("id003", doomed[0].Id);
    }
}
