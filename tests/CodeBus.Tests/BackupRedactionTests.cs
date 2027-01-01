using System.Text.RegularExpressions;
using CodeBus.Core.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر main ٢٧ ديسمبر (عاجل): نسخة Drive يجب أن تكون **قابلة للاستعادة فعلًا** وخالية من أسرار الوصول.
/// (١) PasswordHash يُحذف من الصفوف ⇒ يجب أن يُنشأ NULL، وإلا فشل أول صف مستخدم عند الاستعادة.
/// (٢) drive.clientSecret و drive.refreshToken لا تُصدَّر إطلاقًا.
/// </summary>
public class BackupRedactionTests
{
    [Fact(DisplayName = "نسخة Drive: عمود PasswordHash يُنشأ NULL، وفي النسخة العادية يبقى كما هو")]
    public void PasswordHash_becomes_nullable_only_in_drive_backup()
    {
        Assert.True(BackupRedaction.ForceNullableColumn("Users", "PasswordHash", redact: true));
        Assert.False(BackupRedaction.ForceNullableColumn("Users", "PasswordHash", redact: false));
        // النص الناتج فعلًا في أمر الإنشاء
        var driveLine = BackupRedaction.ColumnDefinition("Users", "PasswordHash", "nvarchar(max)", false, false, redact: true);
        Assert.EndsWith(" NULL", driveLine);
        Assert.DoesNotContain("NOT NULL", driveLine);
        var normalLine = BackupRedaction.ColumnDefinition("Users", "PasswordHash", "nvarchar(max)", false, false, redact: false);
        Assert.EndsWith(" NOT NULL", normalLine);
        // أعمدة أخرى لا تُمسّ
        Assert.False(BackupRedaction.ForceNullableColumn("Users", "UserName", redact: true));
        Assert.False(BackupRedaction.ForceNullableColumn("Tickets", "PasswordHash", redact: true));
    }

    [Theory(DisplayName = "نسخة Drive: مفتاحا أسرار درايف مستثنيان، وغيرهما لا")]
    [InlineData("drive.clientSecret", true)]
    [InlineData("drive.refreshToken", true)]
    [InlineData(" drive.clientSecret ", true)]
    [InlineData("drive.ClientSecret", true)]
    [InlineData("drive.folderId", false)]
    [InlineData("company.name", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Secret_setting_keys_are_skipped(string? key, bool skipped)
    {
        Assert.Equal(skipped, BackupRedaction.SkipRow("AppSettings", key, redact: true));
        Assert.False(BackupRedaction.SkipRow("AppSettings", key, redact: false));   // النسخة المحلية الكاملة لا تُحجب
        Assert.False(BackupRedaction.SkipRow("Tickets", key, redact: true));
    }

    [Fact(DisplayName = "قابلية الاستعادة: NOT NULL بلا قيمة تُفشل أول صف — وNULL تنجح (سبب العطل ثم إصلاحه)")]
    public void Restore_fails_with_not_null_and_works_with_null()
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();

        // ١) الوضع القديم: العمود NOT NULL والصف يأتي بلا قيمة ⇒ فشل الاستعادة (هذا ما حدث فعلًا).
        using (var c = db.CreateCommand())
        {
            c.CommandText = "CREATE TABLE UsersOld (Id INTEGER PRIMARY KEY, UserName TEXT NOT NULL, PasswordHash TEXT NOT NULL);";
            c.ExecuteNonQuery();
        }
        using (var c = db.CreateCommand())
        {
            c.CommandText = "INSERT INTO UsersOld (Id, UserName) VALUES (1, 'owner');";
            var ex = Assert.ThrowsAny<SqliteException>(() => c.ExecuteNonQuery());
            Assert.Contains("NOT NULL", ex.Message);
        }

        // ٢) الوضع بعد الإصلاح: العمود NULL في أمر الإنشاء ⇒ الاستعادة تنجح ويبقى الصف.
        using (var c = db.CreateCommand())
        {
            c.CommandText = "CREATE TABLE UsersNew (Id INTEGER PRIMARY KEY, UserName TEXT NOT NULL, PasswordHash TEXT NULL);";
            c.ExecuteNonQuery();
        }
        using (var c = db.CreateCommand())
        {
            c.CommandText = "INSERT INTO UsersNew (Id, UserName) VALUES (1, 'owner');";
            Assert.Equal(1, c.ExecuteNonQuery());
        }
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT COUNT(*) FROM UsersNew WHERE UserName='owner';";
            Assert.Equal(1L, (long)c.ExecuteScalar()!);
        }
    }
    [Fact(DisplayName = "فحص ملف نسخة: يكشف أسرار درايف ويعرف إن كان PasswordHash يقبل NULL")]
    public void Inspect_file_detects_secrets_and_nullability()
    {
        var bad = "-- نسخة\nCREATE TABLE [dbo].[Users] (\n[Id] int NOT NULL,\n[PasswordHash] nvarchar(max) NOT NULL,\n[UserName] nvarchar(50) NOT NULL\n);\n" +
                  "INSERT INTO [AppSettings] ([Key],[Value]) VALUES (N'drive.clientSecret', N'abc');\n";
        var (hasSecrets, nullable, detail) = BackupRedaction.Inspect(bad);
        Assert.True(hasSecrets);
        Assert.False(nullable);
        Assert.Contains("NOT NULL", detail);

        var good = "-- نسخة مرفوعة إلى Drive: بلا كلمات مرور\nCREATE TABLE [dbo].[Users] (\n[Id] int NOT NULL,\n[PasswordHash] nvarchar(max) NULL,\n[UserName] nvarchar(50) NOT NULL\n);\n" +
                   "INSERT INTO [Users] ([Id],[UserName]) VALUES (1, N'owner');\n";
        var g = BackupRedaction.Inspect(good);
        Assert.False(g.HasSecrets);
        Assert.True(g.PasswordHashNullable);
    }
}