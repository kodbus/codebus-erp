using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CodeBus.Core.Data;

/// <summary>
/// عطب ٢٨ ديسمبر: جدول على SQL Server أُنشئ بأعمدة نصّية لقيم رقمية، فسقطت الشاشة بخطأ
/// <c>InvalidCastException: Unable to cast object of type 'System.String' to type 'System.Decimal'</c>
/// عند أول صف يُقرأ. هذا الفحص يمشي على كل كيانات النموذج (لا على جدول واحد) ويصحّح
/// نوع كل عمود عشري مخزَّن نصًّا إلى decimal(18,2). على SQLite لا يعمل: القيم نصّية بالتصميم.
/// </summary>
public static class SqlServerSchemaFix
{
    private static readonly string[] TextTypes = { "nvarchar", "varchar", "nchar", "char", "text", "ntext" };

    /// <summary>جملة تصحيح عمود واحد: تفرّغ النصوص الفارغة ثم تغيّر النوع. تعمل فقط إن كان النوع نصًّا.</summary>
    public static string BuildDecimalFixSql(string table, string column)
    {
        var types = string.Join(",", TextTypes.Select(t => "'" + t + "'"));
        return $@"IF EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types ty ON c.user_type_id = ty.user_type_id
           WHERE c.object_id = OBJECT_ID('{table}') AND c.name = '{column}' AND ty.name IN ({types}))
BEGIN
    UPDATE [{table}] SET [{column}] = NULL
      WHERE [{column}] IS NOT NULL AND LTRIM(RTRIM(CAST([{column}] AS nvarchar(64)))) = '';
    ALTER TABLE [{table}] ALTER COLUMN [{column}] decimal(18,2) NULL;
END";
    }

    /// <summary>يمشي على كل الكيانات والأعمدة العشرية في النموذج ويصحّح ما كان نصًّا. يعيد عدد الجمل المنفَّذة.</summary>
    public static async Task<int> NormalizeDecimalColumnsAsync(CodeBusDbContext db, CancellationToken ct = default)
    {
        if (!db.Database.IsSqlServer()) return 0;
        var done = 0;
        foreach (var (table, column) in DecimalColumns(db.Model))
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(BuildDecimalFixSql(table, column), ct);
                done++;
            }
            catch
            {
                // عمود واحد لا يُسقط التشغيل: لو تعذّر تحويله يبقى كما هو ويُصلح يدويًا.
            }
        }
        return done;
    }

    /// <summary>
    /// جملة تصحيح عمود تاريخ: إن كان نصًّا على SQL Server (ميراث نقل من SQLite) يُحوَّل إلى datetime2
    /// بعد تنظيفه — وإلا سقطت أي شاشة تقرأه بـInvalidCastException (String→DateTime).
    /// </summary>
    public static string BuildDateFixSql(string table, string column)
    {
        var types = string.Join(",", TextTypes.Select(t => "'" + t + "'"));
        return $@"IF EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types ty ON c.user_type_id = ty.user_type_id
           WHERE c.object_id = OBJECT_ID('{table}') AND c.name = '{column}' AND ty.name IN ({types}))
BEGIN
    UPDATE [{table}] SET [{column}] = CONVERT(varchar(33), TRY_CONVERT(datetime2, [{column}]), 126)
      WHERE [{column}] IS NOT NULL AND LTRIM(RTRIM(CAST([{column}] AS nvarchar(64)))) <> '';
    UPDATE [{table}] SET [{column}] = NULL
      WHERE [{column}] IS NOT NULL AND LTRIM(RTRIM(CAST([{column}] AS nvarchar(64)))) = '';
    ALTER TABLE [{table}] ALTER COLUMN [{column}] datetime2 NULL;
END";
    }

    /// <summary>يمشي على كل أعمدة التاريخ في النموذج ويحوّل ما كان نصًّا إلى datetime2. يعيد عدد الجمل المنفَّذة.</summary>
    public static async Task<int> NormalizeDateColumnsAsync(CodeBusDbContext db, CancellationToken ct = default)
    {
        if (!db.Database.IsSqlServer()) return 0;
        var done = 0;
        foreach (var (table, column) in DateColumns(db.Model))
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(BuildDateFixSql(table, column), ct);
                done++;
            }
            catch
            {
                // عمود واحد لا يُسقط التشغيل.
            }
        }
        return done;
    }

    /// <summary>أزواج (جدول، عمود) لكل خاصية تاريخ (غير قابلة للفرز نصًّا) في النموذج.</summary>
    public static IEnumerable<(string Table, string Column)> DateColumns(IModel model)
    {
        foreach (var entity in model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (string.IsNullOrWhiteSpace(table)) continue;
            foreach (var prop in entity.GetProperties())
            {
                var clr = Nullable.GetUnderlyingType(prop.ClrType) ?? prop.ClrType;
                if (clr != typeof(DateTime) && clr != typeof(DateTimeOffset)) continue;
                var column = prop.GetColumnName(StoreObjectIdentifier.Table(table!, entity.GetSchema()));
                if (!string.IsNullOrWhiteSpace(column)) yield return (table!, column!);
            }
        }
    }

    /// <summary>أزواج (جدول، عمود) لكل خاصية عشرية في النموذج — تُستخدم في الفحص والاختبار.</summary>
    public static IEnumerable<(string Table, string Column)> DecimalColumns(IModel model)
    {
        foreach (var entity in model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (string.IsNullOrWhiteSpace(table)) continue;
            foreach (var prop in entity.GetProperties())
            {
                var clr = Nullable.GetUnderlyingType(prop.ClrType) ?? prop.ClrType;
                if (clr != typeof(decimal)) continue;
                var column = prop.GetColumnName(StoreObjectIdentifier.Table(table!, entity.GetSchema()));
                if (!string.IsNullOrWhiteSpace(column)) yield return (table!, column!);
            }
        }
    }
}
