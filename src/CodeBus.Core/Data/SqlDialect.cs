using System.Text.RegularExpressions;

namespace CodeBus.Core.Data;

/// <summary>
/// ترجمة صيغ SQL التي تختلف بين SQLite وSQL Server في الأوامر المكتوبة يدويًا (ADO مباشرة،
/// فلا تمرّ على طبقة ترجمة EF). عطل ٢٦ ديسمبر: `LIMIT` في ShiftService أوقف شاشات الوردية بـ500.
/// </summary>
public static class SqlDialect
{
    private static readonly Regex LimitTail = new(@"\s+LIMIT\s+(?<n>@?\w+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>على SQL Server يُحوَّل `... LIMIT n` إلى `SELECT TOP n ...`، وعلى SQLite يبقى كما هو.</summary>
    public static string Apply(string sql, bool isSqlServer)
    {
        if (!isSqlServer || string.IsNullOrWhiteSpace(sql)) return sql;
        var m = LimitTail.Match(sql);
        if (!m.Success) return sql;
        var n = m.Groups["n"].Value;
        var top = n.StartsWith('@') ? $"TOP ({n})" : $"TOP {n}";
        var body = LimitTail.Replace(sql, string.Empty);
        var i = body.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return body;
        // بعد DISTINCT إن وُجد، وإلا بعد SELECT مباشرة.
        var insertAt = i + "SELECT".Length;
        var rest = body[insertAt..];
        var distinct = Regex.Match(rest, @"^\s+DISTINCT", RegexOptions.IgnoreCase);
        if (distinct.Success) insertAt += distinct.Length;
        return body.Insert(insertAt, " " + top);
    }
}
