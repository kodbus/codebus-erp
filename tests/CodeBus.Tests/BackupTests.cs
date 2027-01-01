using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CodeBus.Tests;

/// <summary>النسخ الاحتياطي: نسخة حقيقية من ملف القاعدة، واستعادة تُرجع البيانات، ونسخة أمان قبل الاستعادة.</summary>
public class BackupTests
{
    [Fact(DisplayName = "النسخ الاحتياطي: تُؤخذ نسخة، والاستعادة ترجع البيانات المفقودة، وتُحفظ نسخة أمان قبلها")]
    public async Task Backup_CreateAndRestore()
    {
        var dir = Path.Combine(Path.GetTempPath(), "codebus-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "codebus.db");
        try
        {
            var builder = new DbContextOptionsBuilder<CodeBus.Core.Data.CodeBusDbContext>();
            CodeBus.Core.Data.DatabaseSetup.Configure(builder, CodeBus.Core.Data.DbProvider.Sqlite, $"Data Source={dbPath}");
            var options = builder.Options;

            await using var fx = new TestDb();
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = $"Data Source={dbPath}" })
                .Build();

            await using (var db = new CodeBus.Core.Data.CodeBusDbContext(options))
            {
                await CodeBus.Core.Data.DatabaseInitializer.InitializeAsync(db);
                db.Offices.Add(new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            await using (var db = new CodeBus.Core.Data.CodeBusDbContext(options))
            {
                var audit = new AuditService(db, fx.Clock);
                var service = new BackupService(db, audit, config);
                var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
                db.Users.Add(owner);
                await db.SaveChangesAsync();
                var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

                var made = await service.CreateAsync(actor, "قبل التجربة");
                Assert.True(made.Succeeded, made.Error);
                Assert.True(made.Value!.Bytes > 0);
                Assert.Single(service.List());

                // نضيف مكتبًا ثانيًا بعد النسخة، ثم نستعيد فيجب أن يختفي
                db.Offices.Add(new Office { Code = "B", Name = "مكتب ثانٍ", IsActive = true, CreatedAtUtc = DateTime.UtcNow });
                await db.SaveChangesAsync();
                Assert.Equal(2, await db.Offices.CountAsync());

                var restored = await service.RestoreAsync(actor, made.Value!.Name);
                Assert.True(restored.Succeeded, restored.Error);

                Assert.Contains(service.List(), f => f.Name.StartsWith("before-restore-"));
            }

            await using (var check = new CodeBus.Core.Data.CodeBusDbContext(options))
                Assert.Equal(1, await check.Offices.CountAsync());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
