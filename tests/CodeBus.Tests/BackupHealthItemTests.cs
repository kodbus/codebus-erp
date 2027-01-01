using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر main ١ يناير: بند «النسخ الاحتياطي» في فحص السلامة لا يقيس مجلد الخادم وحده.
/// وجود خطأ مسجَّل، أو آخر رفع إلى Drive أقدم من ٢٤ ساعة، يجعل البند «خطأ» لا «تنبيه».
/// </summary>
public class BackupHealthItemTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, HealthCheckService Health, SettingsService Settings)> BuildAsync()
    {
        var fx = new TestDb(new DateTime(2027, 1, 1, 6, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var audit = new AuditService(db, fx.Clock);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = $"Data Source={fx.Path}"
            }).Build();
        var backup = new BackupService(db, audit, config);
        var boxes = new CashBoxService(db, fx.Clock, audit);
        var settings = new SettingsService(db);
        var health = new HealthCheckService(db, backup, boxes, fx.Clock, settings);
        return (fx, db, health, settings);
    }

    private static HealthCheckService.Item BackupItem(IReadOnlyList<HealthCheckService.Item> items)
        => items.Single(i => i.Key == "backup");

    [Fact(DisplayName = "بند النسخ: خطأ مسجَّل أو رفع Drive أقدم من ٢٤ ساعة = «خطأ» لا «تنبيه»")]
    public async Task Backup_Item_Fails_On_Drive_Error_Or_Stale_Upload()
    {
        var (fx, db, health, settings) = await BuildAsync();
        await using var _fx = fx;
        await using var _db = db;

        // ١) خطأ مسجَّل + رفع قديم (٣٠ ساعة)
        await settings.SetAsync(AutoBackupService.LastErrorKey, "فشل تجريبي في الرفع");
        await settings.SetAsync(DriveBackupService.LastUploadKey,
            $"backup-old.sql|{fx.Clock.UtcNow.AddHours(-30):O}|5700000");
        var items = await health.RunChecksAsync();
        var item = BackupItem(items);
        Assert.Equal("fail", item.State);
        Assert.Contains("فشل تجريبي في الرفع", item.Detail);

        // ٢) بلا خطأ ورفع حديث (ساعتان) = لا «خطأ»
        await settings.SetAsync(AutoBackupService.LastErrorKey, "");
        await settings.SetAsync(DriveBackupService.LastUploadKey,
            $"backup-new.sql|{fx.Clock.UtcNow.AddHours(-2):O}|5700000");
        items = await health.RunChecksAsync();
        item = BackupItem(items);
        Assert.NotEqual("fail", item.State);
        Assert.Contains("آخر رفع ناجح إلى Drive", item.Detail);

        // ٣) رفع قديم (٢٦ ساعة) بلا خطأ = «خطأ»
        await settings.SetAsync(DriveBackupService.LastUploadKey,
            $"backup-stale.sql|{fx.Clock.UtcNow.AddHours(-26):O}|5700000");
        items = await health.RunChecksAsync();
        Assert.Equal("fail", BackupItem(items).State);

        // ٤) لا رفع مسجَّل إطلاقًا = «خطأ»
        await settings.SetAsync(DriveBackupService.LastUploadKey, "");
        items = await health.RunChecksAsync();
        Assert.Equal("fail", BackupItem(items).State);
    }
}
