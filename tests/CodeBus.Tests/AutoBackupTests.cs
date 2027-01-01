using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// النسخة التلقائية: تُؤخذ وتُسجَّل، وتُرفع/تُنبَّه عند تعذّر الرفع، ويُحفظ آخر ١٤ تلقائية فقط،
/// والنسخ اليدوية لا تُحذف أبدًا، والفشل يظهر على الشاشة لا يمرّ بصمت.
/// </summary>
public class AutoBackupTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        public string Dir { get; }
        public string DbPath { get; }
        public DbContextOptions<CodeBus.Core.Data.CodeBusDbContext> Options { get; }
        public IConfiguration Config { get; }

        public Fixture(string? dbPathOverride = null)
        {
            Dir = Path.Combine(Path.GetTempPath(), "codebus-auto-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            DbPath = Path.Combine(Dir, "codebus.db");
            var builder = new DbContextOptionsBuilder<CodeBus.Core.Data.CodeBusDbContext>();
            CodeBus.Core.Data.DatabaseSetup.Configure(builder, CodeBus.Core.Data.DbProvider.Sqlite, $"Data Source={DbPath}");
            Options = builder.Options;
            Config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = $"Data Source={dbPathOverride ?? DbPath}"
                })
                .Build();
        }

        public async Task InitAsync()
        {
            await using var db = new CodeBus.Core.Data.CodeBusDbContext(Options);
            await CodeBus.Core.Data.DatabaseInitializer.InitializeAsync(db);
        }

        public async ValueTask DisposeAsync()
        {
            await Task.CompletedTask;
            try { Directory.Delete(Dir, true); } catch { }
        }
    }

    [Fact(DisplayName = "النسخة التلقائية: ١٥ تشغيلًا تُبقي ١٤، والنسخة اليدوية تبقى، والحالة تُسجَّل")]
    public async Task Auto_Keeps14_AndNeverDeletesManual()
    {
        await using var fx = new Fixture();
        await fx.InitAsync();
        await using var db = new CodeBus.Core.Data.CodeBusDbContext(fx.Options);
        var clock = new SystemClock();
        var audit = new AuditService(db, clock);
        var backup = new BackupService(db, audit, fx.Config);
        var settings = new SettingsService(db);
        var drive = new DriveBackupService(settings, backup);
        var auto = new AutoBackupService(backup, drive, settings);

        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var manual = await backup.CreateAsync(actor, "نسخة المالك بيده");
        Assert.True(manual.Succeeded, manual.Error);

        OperationResult<string> last = OperationResult<string>.Ok("");
        for (var i = 0; i < AutoBackupService.KeepAutomatic + 1; i++)
            last = await auto.RunAsync("تجربة", CancellationToken.None);
        Assert.True(last.Succeeded, last.Error);

        var files = backup.List();
        var autos = files.Where(f => BackupService.IsAutomatic(f.Name)).ToList();
        Assert.Equal(AutoBackupService.KeepAutomatic, autos.Count);
        Assert.Contains(files, f => f.Name == manual.Value!.Name);   // اليدوية لم تُمسّ

        var state = await auto.StateAsync();
        Assert.NotNull(state.LastUtc);
        Assert.StartsWith(BackupService.AutoPrefix, state.LastName);
        Assert.True(state.LastBytes > 0);
        Assert.Contains("غير مربوط", state.LastDrive);
        Assert.Null(state.LastError);   // عدم الربط ليس فشلًا
    }

    [Fact(DisplayName = "النسخة التلقائية: الفشل يُسجَّل ويظهر على الشاشة")]
    public async Task Auto_FailureIsRecorded()
    {
        await using var fx = new Fixture();
        await fx.InitAsync();
        var missing = Path.Combine(fx.Dir, "nope", "codebus.db");
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = $"Data Source={missing}" })
            .Build();

        await using var db = new CodeBus.Core.Data.CodeBusDbContext(fx.Options);
        var audit = new AuditService(db, new SystemClock());
        var backup = new BackupService(db, audit, cfg);
        var settings = new SettingsService(db);
        var auto = new AutoBackupService(backup, new DriveBackupService(settings, backup), settings);

        var result = await auto.RunAsync("تجربة", CancellationToken.None);
        Assert.False(result.Succeeded);
        var state = await auto.StateAsync();
        Assert.NotNull(state.LastError);
        Assert.Contains("فشل", state.LastError);
    }

    [Fact(DisplayName = "النسخة التلقائية: التوقيت — ٢:٠٠ ص القاهرة، ولا تتكرر في نفس اليوم")]
    public void Auto_Schedule()
    {
        var at1 = Fmt.FromCairo(new DateTime(2026, 12, 25, 1, 30, 0));
        Assert.False(AutoBackupService.ShouldRun(at1, null));

        var at3 = Fmt.FromCairo(new DateTime(2026, 12, 25, 3, 0, 0));
        Assert.True(AutoBackupService.ShouldRun(at3, null));

        var today2 = Fmt.FromCairo(new DateTime(2026, 12, 25, 2, 5, 0));
        Assert.False(AutoBackupService.ShouldRun(at3, today2));

        var yesterday2 = Fmt.FromCairo(new DateTime(2026, 12, 24, 2, 5, 0));
        Assert.True(AutoBackupService.ShouldRun(at3, yesterday2));

        var next = Fmt.ToCairo(AutoBackupService.NextRunUtc(at1));
        Assert.Equal(new DateTime(2026, 12, 25, 2, 0, 0), next);
        var nextAfter = Fmt.ToCairo(AutoBackupService.NextRunUtc(at3));
        Assert.Equal(new DateTime(2026, 12, 26, 2, 0, 0), nextAfter);
    }
}
