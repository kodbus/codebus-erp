using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// رقم عملية فريد لكل كتابة (قرار المالك ٣١ ديسمبر): ضغط الزر مرتين أو إعادة المحاولة عند ضعف النت
/// لا تُنتج تذكرة ثانية ولا خصمًا ثانيًا. المفتاح يُولَّد عند فتح النموذج، والخادم يرفض تكراره.
/// </summary>
public sealed class IdempotencyService
{
    private readonly CodeBusDbContext _db;

    public IdempotencyService(CodeBusDbContext db) => _db = db;

    /// <summary>يحجز المفتاح. يرجع false إذا كان مستعملًا من قبل (عملية مكرَّرة).</summary>
    public async Task<bool> TryReserveAsync(string? key, string scope, CancellationToken ct = default)
    {
        var k = (key ?? "").Trim();
        if (k.Length < 8 || k.Length > 80) return true; // بلا مفتاح: لا نمنع (توافق مع النماذج القديمة)
        await EnsureTableAsync(ct);
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                Data.SqlDialect.Apply("INSERT INTO IdempotencyKeys (Key, Scope, CreatedAtUtc) VALUES ({0}, {1}, {2})",
                    _db.Database.IsSqlServer()),
                new object[] { scope + ":" + k, scope, DateTime.UtcNow }, ct);
            return true;
        }
        catch (Exception ex)
        {
            // لا نُوقف البيع أبدًا بسبب تعطّل الحارس: نرفض فقط عند تكرار مؤكد، وإلا نسمح.
            if (IsDuplicate(ex)) return false;
            return true;
        }
    }

    /// <summary>إلغاء الحجز عند فشل العملية نفسها، حتى يستطيع الموظف إعادة المحاولة بالمفتاح نفسه.</summary>
    public async Task ReleaseAsync(string? key, string scope, CancellationToken ct = default)
    {
        var k = (key ?? "").Trim();
        if (k.Length < 8) return;
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                Data.SqlDialect.Apply("DELETE FROM IdempotencyKeys WHERE Key = {0}", _db.Database.IsSqlServer()),
                new object[] { scope + ":" + k }, ct);
        }
        catch { /* لا يوقف العملية */ }
    }

    /// <summary>هل السبب تكرار مفتاح (SQLite 19 / SQL Server 2627 و2601)؟ أي خطأ آخر لا يمنع البيع.</summary>
    private static bool IsDuplicate(Exception ex)
    {
        var text = ex.ToString();
        if (text.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Contains("PRIMARY KEY", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Contains("2627") || text.Contains("2601")) return true;
        return false;
    }

    private async Task EnsureTableAsync(CancellationToken ct)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                _db.Database.IsSqlServer()
                    ? "IF OBJECT_ID(N'[dbo].[IdempotencyKeys]', N'U') IS NULL CREATE TABLE [dbo].[IdempotencyKeys] ([Key] nvarchar(120) NOT NULL CONSTRAINT [PK_IdempotencyKeys] PRIMARY KEY, [Scope] nvarchar(40) NOT NULL, [CreatedAtUtc] datetime2 NOT NULL);"
                    : "CREATE TABLE IF NOT EXISTS IdempotencyKeys (Key TEXT NOT NULL PRIMARY KEY, Scope TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL);",
                ct);
        }
        catch { /* الجدول يُنشأ في التهيئة أيضًا */ }
    }
}
