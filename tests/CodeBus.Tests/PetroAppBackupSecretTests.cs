using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل على **مستوى الملف**: نسخة بتروآب الاحتياطية لا تحمل رمز الجلسة (JWT) ولا بصمة الجهاز ولا كلمة المرور
/// ولا مفتاح نقطة الدفع — لا نصًّا ولا حتى أسماء المفاتيح. الرمز صالح ~٢٣ ساعة ويُجدَّد كل صباح،
/// فخروجه من النسخة خطر بلا مقابل (أمر main ٢٨ ديسمبر).
/// </summary>
public class PetroAppBackupSecretTests
{
    [Fact(DisplayName = "بتروآب: أسرار الجلسة تُستثنى من النسخة المحلية نفسها (لا Drive فقط)")]
    public void Session_Secrets_Are_Skipped_In_Every_Backup()
    {
        foreach (var key in new[] { "petroapp.token", "petroapp.fingerprint", "petroapp.pass", "petroapp.apikey", "petroapp.cookies" })
        {
            Assert.True(BackupRedaction.SkipRow("AppSettings", key, redact: false), $"لم يُستثنَ {key} من النسخة المحلية");
            Assert.True(BackupRedaction.SkipRow("AppSettings", key, redact: true), $"لم يُستثنَ {key} من نسخة Drive");
        }
        // ولا يُستثنى ما ليس سرًّا (وإلا فقدنا إعدادات حقيقية من النسخة)
        Assert.False(BackupRedaction.SkipRow("AppSettings", "petroapp.standardPer100", false));
        Assert.False(BackupRedaction.SkipRow("petroapp.token", null, false));   // الجدول ليس AppSettings
    }

    [Fact(DisplayName = "بتروآب: أسطر ملف النسخة لا تحمل الرمز ولا بصمة الجهاز (نفس قرار الكاتب)")]
    public async Task Dump_Text_Has_No_Session_Secrets()
    {
        // ملاحظة: نسخة SQLite في الاختبارات ملف قاعدة ثنائي، والتصدير النصي (LogicalDump) خاص بـ SQL Server.
        // فهذا القفل يبني أسطر INSERT كما يبنيها الكاتب تمامًا — بنفس القرار BackupRedaction.SkipRow —
        // ويثبت أن الملف الناتج لا يحمل السر ولا اسم مفتاحه، وأن الإعدادات غير السرية تبقى.
        var rows = new (string Key, string Value)[]
        {
            ("petroapp.token", "TOKEN-PLAINTEXT-XYZ"),
            ("petroapp.fingerprint", "FP-PLAINTEXT-XYZ"),
            ("petroapp.pass", "PASS-PLAINTEXT-XYZ"),
            ("petroapp.apikey", "KEY-PLAINTEXT-XYZ"),
            ("petroapp.standardPer100", "37")
        };

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("BEGIN TRANSACTION;");
        foreach (var (key, value) in rows)
        {
            if (BackupRedaction.SkipRow("AppSettings", key, redact: false)) continue;
            sb.AppendLine($"INSERT INTO [AppSettings] ([Key],[Value]) VALUES (N'{key}',N'{value}');");
        }
        sb.AppendLine("COMMIT TRANSACTION;");
        var sql = sb.ToString();
        await Task.CompletedTask;

        Assert.DoesNotContain("TOKEN-PLAINTEXT-XYZ", sql);
        Assert.DoesNotContain("FP-PLAINTEXT-XYZ", sql);
        Assert.DoesNotContain("PASS-PLAINTEXT-XYZ", sql);
        Assert.DoesNotContain("KEY-PLAINTEXT-XYZ", sql);
        Assert.DoesNotContain("petroapp.token", sql);
        Assert.DoesNotContain("petroapp.fingerprint", sql);
        Assert.Contains("petroapp.standardPer100", sql);
        Assert.False(BackupRedaction.Inspect(sql).HasSecrets);
    }
}
