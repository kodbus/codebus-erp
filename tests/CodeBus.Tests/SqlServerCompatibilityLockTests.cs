using System.Text.RegularExpressions;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أقفال توافق SQL Server: تمنع رجوع أعطال نقل القاعدة (٢٦ ديسمبر) مع أي بناء لاحق.
/// كل اختبار يقرأ الشيفرة نفسها، ويفشل إذا عاد النمط الممنوع.
/// </summary>
public class SqlServerCompatibilityLockTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static IEnumerable<string> SrcFiles()
        => Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories);

    private static string Read(string relative)
        => File.ReadAllText(Path.Combine(Root(), relative));

    // ── ١) LIMIT لا يُكتب إلا داخل فرع مزوّد
    [Fact(DisplayName = "لا LIMIT غير مشروط: كل LIMIT إما في فرع مزوّد أو في ملف SQLite صريح")]
    public void No_Unconditional_Limit()
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SqliteToSqlServerDdl.cs",   // المترجم نفسه
            "DatabaseInitializer.cs"     // كل أوامره داخل فرع SQLite بعد return مبكر
        };
        var offenders = new List<string>();
        foreach (var file in SrcFiles())
        {
            if (allowed.Contains(Path.GetFileName(file))) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (!Regex.IsMatch(line, @"\bLIMIT\b")) continue;
                // فرع صريح: شرط مزوّد في نفس السطر، أو تمرير عبر SqlDialect.Apply (فرع واحد مُختبَر باختبار وحدة).
                if (line.Contains('?') || line.Contains("IsSql") || line.Contains("SqlDialect.Apply")) continue;
                if (line.TrimStart().StartsWith("//")) continue;                 // تعليق
                offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }
        Assert.True(offenders.Count == 0, "LIMIT بلا فرع مزوّد:\n" + string.Join("\n", offenders));
    }

    // ── ٢) لا نص استثناء في الواجهة
    [Fact(DisplayName = "لا ex.Message في Fail أو TempData أو ModelState")]
    public void No_Raw_Exception_Message_In_Ui()
    {
        var offenders = new List<string>();
        foreach (var file in SrcFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"(Fail\s*\([^;]{0,200}?|TempData\[[^\]]*\][^;]{0,120}?|ModelState\.AddModelError\([^;]{0,200}?)(ex|e|err|sqlEx|dbEx)\.Message"))
                offenders.Add($"{Path.GetFileName(file)}: {m.Value.Trim()}");
        }
        Assert.True(offenders.Count == 0, "نص استثناء يصل للمستخدم:\n" + string.Join("\n", offenders));
    }

    // ── ٣) الشاشات لا تفحص القاعدة بنفسها
    [Fact(DisplayName = "لا PRAGMA ولا BackupService.List داخل Controllers")]
    public void Controllers_Do_Not_Run_Db_Checks()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "src", "CodeBus.Web", "Controllers"), "*.cs"))
        {
            var text = File.ReadAllText(file);
            if (text.Contains("PRAGMA", StringComparison.OrdinalIgnoreCase)) offenders.Add($"{Path.GetFileName(file)}: PRAGMA");
            if (text.Contains("_backup.List()", StringComparison.Ordinal)) offenders.Add($"{Path.GetFileName(file)}: _backup.List()");
        }
        Assert.True(offenders.Count == 0, "فحص قاعدة داخل متحكم:\n" + string.Join("\n", offenders));
    }

    // ── ٤) القيود تُنشأ من الكود
    [Fact(DisplayName = "قيود SQL Server تُنشأ في التهيئة لا يدويًا")]
    public void SqlServer_Constraints_Are_Created_By_Initializer()
    {
        var text = Read(Path.Combine("src", "CodeBus.Core", "Data", "DatabaseInitializer.cs"));
        Assert.Contains("UX_Tickets_Trip_Seat_Active", text);
        Assert.Contains("CK_Treasury_Amount_Positive", text);
        Assert.Contains("CK_JournalLine_One_Side", text);
        var start = text.IndexOf("ApplySqlServerConstraintsAsync(CodeBusDbContext", StringComparison.Ordinal);
        Assert.True(start > 0, "دالة القيود غير موجودة");
        var body = text[start..];
        var open = body.IndexOf('{');
        var close = body.IndexOf("\n    }", open, StringComparison.Ordinal);
        Assert.True(close - open > 200, "جسم دالة القيود فارغ");
    }

    // ── ٥) حارس المخطط يعمل على المزوّدين
    [Fact(DisplayName = "حارس المخطط يقرأ INFORMATION_SCHEMA على SQL Server")]
    public void SchemaGuard_Is_Provider_Aware()
    {
        var text = Read(Path.Combine("src", "CodeBus.Core", "Data", "SchemaGuard.cs"));
        Assert.Contains("INFORMATION_SCHEMA.COLUMNS", text);
        Assert.Contains("INFORMATION_SCHEMA.TABLES", text);
    }

    // ── ٦) النسخ تتبع المزوّد
    [Fact(DisplayName = "قائمة النسخ تتبع امتداد المزوّد لا .db ثابتة")]
    public void Backup_List_Follows_Provider()
    {
        var text = Read(Path.Combine("src", "CodeBus.Core", "Services", "BackupService.cs"));
        Assert.Contains("BackupPattern", text);
        Assert.DoesNotContain("Directory.GetFiles(BackupDirectory, \"*.db\")", text);
    }
}
