using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Data;

/// <summary>
/// حارس المخطط (أمر main ٢٥ ديسمبر): يقارن **كل** كيان في النموذج بأعمدة الجدول الفعلي في قاعدة البيانات،
/// ويسمّي الجدول والعمود الناقص. سبب وجوده: ثلاثة أعطال 500 في يوم واحد سببها عمود في النموذج
/// لم يُضَف إلى ترقية قاعدة قائمة (TrackToken · أعمدة السلف · غيرهما).
/// </summary>
public static class SchemaGuard
{
    public sealed record Missing(string Table, string Column);

    /// <summary>
    /// الأعمدة الموجودة فعلًا لكل جدول — لكل مزوّد مصدره:
    /// SQLite من sqlite_master وpragma_table_info، وSQL Server من INFORMATION_SCHEMA.
    /// (كان SQLite فقط، فكان الحارس لا يعمل على قاعدة الحيّة إطلاقًا — أمر ٢٦ ديسمبر.)
    /// </summary>
    private static async Task<Dictionary<string, HashSet<string>>> ActualAsync(CodeBusDbContext db, CancellationToken ct)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (db.Database.IsSqlServer())
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT c.TABLE_NAME, c.COLUMN_NAME
FROM INFORMATION_SCHEMA.COLUMNS c
JOIN INFORMATION_SCHEMA.TABLES t ON t.TABLE_NAME = c.TABLE_NAME AND t.TABLE_TYPE = 'BASE TABLE'";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var table = r.GetString(0);
                var column = r.GetString(1);
                if (!map.TryGetValue(table, out var set)) map[table] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(column);
            }
            return map;
        }

        var tables = await db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type='table'").ToListAsync(ct);
        foreach (var t in tables)
        {
            var cols = await db.Database
                .SqlQueryRaw<string>($"SELECT name AS Value FROM pragma_table_info('{t.Replace("'", "''")}')")
                .ToListAsync(ct);
            map[t] = new HashSet<string>(cols, StringComparer.OrdinalIgnoreCase);
        }
        return map;
    }

    /// <summary>يرجع كل عمود في النموذج غير موجود في القاعدة — فارغة يعني المخطط متوافق.</summary>
    public static async Task<IReadOnlyList<Missing>> MissingColumnsAsync(CodeBusDbContext db, CancellationToken ct = default)
    {
        var actual = await ActualAsync(db, ct);
        var missing = new List<Missing>();
        foreach (var et in db.Model.GetEntityTypes())
        {
            var table = et.GetTableName();
            if (string.IsNullOrWhiteSpace(table)) continue;
            if (et.IsOwned()) continue;
            if (!actual.TryGetValue(table!, out var cols)) { missing.Add(new Missing(table!, "*")); continue; }
            foreach (var p in et.GetProperties())
            {
                var col = p.GetColumnName();
                if (string.IsNullOrWhiteSpace(col)) continue;
                if (!cols.Contains(col!)) missing.Add(new Missing(table!, col!));
            }
        }
        return missing;
    }

    /// <summary>سطر سجل واضح عند بدء التشغيل — لا يُخفي شيئًا ولا يوقف التطبيق.</summary>
    public static string Describe(IReadOnlyList<Missing> missing) =>
        "مخطط قاعدة البيانات ناقص: " + string.Join(" · ", missing.Select(m => $"{m.Table}.{m.Column}"));
}
