using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تقليم النسخ اليدوية (قرار المالك ٢٦ ديسمبر): يبقى آخر ١٠ أو آخر ٧ أيام أيهما أكثر،
/// ولا تُحذف نسخة عمرها أقل من ٧ أيام أبدًا.
/// </summary>
public class ManualPruneTests
{
    private static (string, DateTime) M(string name, int daysAgo, DateTime now) => (name, now.AddDays(-daysAgo));

    [Fact]
    public void Keeps_last_ten_when_they_are_older_than_seven_days()
    {
        var now = new DateTime(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc);
        var list = Enumerable.Range(1, 15).Select(i => M($"backup-{i:00}.sql", i * 2, now)).ToList(); // كلها أقدم من ٧ أيام
        var plan = BackupService.ManualPrunePlan(list, now, 10, 7);
        Assert.Equal(5, plan.Count);                       // يُحذف الأقدم ٥
        Assert.DoesNotContain("backup-01.sql", plan);      // الأحدث يبقى
        Assert.Contains("backup-15.sql", plan);            // الأقدم يُحذف
    }

    [Fact]
    public void Keeps_everything_inside_seven_days_even_if_more_than_ten()
    {
        var now = new DateTime(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc);
        // ١٤ نسخة كلها اليوم + نسختان قديمتان
        var fresh = Enumerable.Range(1, 14).Select(i => ($"fresh-{i:00}.sql", now.AddHours(-i))).ToList();
        var old = new List<(string, DateTime)> { ("old-1.sql", now.AddDays(-10)), ("old-2.sql", now.AddDays(-20)) };
        var plan = BackupService.ManualPrunePlan(fresh.Concat(old), now, 10, 7);
        Assert.Equal(2, plan.Count);                        // القديمتان فقط
        Assert.Contains("old-1.sql", plan);
        Assert.Contains("old-2.sql", plan);
    }

    [Fact]
    public void Never_deletes_a_backup_younger_than_seven_days()
    {
        var now = new DateTime(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc);
        var list = Enumerable.Range(0, 12).Select(i => ($"recent-{i}.sql", now.AddDays(-6.9))).ToList();
        var plan = BackupService.ManualPrunePlan(list, now, 3, 7);
        Assert.Empty(plan);
    }
}
