using System.Text;
using System.Text.RegularExpressions;

namespace CodeBus.Core.Data;

/// <summary>
/// ترجمة أوامر إنشاء الجداول من صيغة SQLite إلى SQL Server (قرار المالك ٢٥ ديسمبر: الانتقال إلى SQL Server 2025).
/// الخدمات تنشئ نحو خمسين جدولًا بـ«CREATE TABLE IF NOT EXISTS» بصيغة SQLite؛ هذه الترجمة تجعل نفس الأمر
/// صالحًا على SQL Server بلا تغيير كل خدمة: النوع، والمفتاح التلقائي، والشرط «إن لم يكن موجودًا».
/// الترجمة محافظة: أي أمر لا تعرفه تُعيده كما هو ليفشل بصوت مسموع بدل أن يمرّ صامتًا.
/// </summary>
public static class SqliteToSqlServerDdl
{
    /// <summary>ترجمة «CREATE INDEX IF NOT EXISTS» إلى صيغة SQL Server (فهرس مفلتر أو عادي).</summary>
    public static string TranslateIndex(string sqliteSql)
    {
        var m = Regex.Match(sqliteSql,
            @"^\s*CREATE\s+(?<uniq>UNIQUE\s+)?INDEX\s+IF\s+NOT\s+EXISTS\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s+ON\s+(?:""|\[)?(?<table>[A-Za-z_][A-Za-z0-9_]*)(?:""|\])?\s*(?<rest>\([\s\S]*)$",
            RegexOptions.IgnoreCase);
        if (!m.Success) return sqliteSql;
        var uniq = m.Groups["uniq"].Success ? "UNIQUE " : "";
        var name = m.Groups["name"].Value;
        var rest = m.Groups["rest"].Value;
        // اقتباس أسماء الأعمدة داخل الأقواس فقط، وترك شرط WHERE كما هو.
        var close = rest.IndexOf(')');
        var cols = close > 0 ? rest[..(close + 1)] : rest;
        var tail = close > 0 ? rest[(close + 1)..] : string.Empty;
        cols = Regex.Replace(cols, @"[\""\[]?([A-Za-z_][A-Za-z0-9_]*)[\""\]]?", "[$1]");
        cols = Regex.Replace(cols, @"\[(ASC|DESC)\]", "$1", RegexOptions.IgnoreCase);
        rest = cols + tail;
        var sb = new StringBuilder();
        sb.AppendLine($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{name}')");
        sb.AppendLine($"CREATE {uniq}INDEX [{name}] ON [{m.Groups["table"].Value}] {rest.TrimEnd(';')};");
        return sb.ToString();
    }

    /// <summary>هل هذا الأمر أمر إنشاء فهرس بصيغة SQLite؟</summary>
    public static bool IsCreateIndex(string sql) =>
        Regex.IsMatch(sql, @"^\s*CREATE\s+(UNIQUE\s+)?INDEX\s+IF\s+NOT\s+EXISTS\s", RegexOptions.IgnoreCase);

    /// <summary>
    /// ترجمة «ALTER TABLE .. ADD COLUMN» بصيغة SQLite إلى صيغة SQL Server مع تجاهل العمود إن كان موجودًا.
    /// ضروري لأن كثيرًا من الأعمدة في قاعدة الحيّة أُضيفت بهذه الأوامر ولا وجود لها في نموذج EF.
    /// </summary>
    public static string TranslateAddColumn(string sqliteSql)
    {
        var m = Regex.Match(sqliteSql,
            @"^\s*ALTER\s+TABLE\s+(?:""|\[)?(?<table>[A-Za-z_][A-Za-z0-9_]*)(?:""|\])?\s+ADD\s+(?:COLUMN\s+)?(?:""|\[)?(?<col>[A-Za-z_][A-Za-z0-9_]*)(?:""|\])?\s+(?<type>[A-Za-z]+)(?<rest>[^;]*);?\s*$",
            RegexOptions.IgnoreCase);
        if (!m.Success) return sqliteSql;
        var table = m.Groups["table"].Value;
        var col = m.Groups["col"].Value;
        var type = m.Groups["type"].Value.ToUpperInvariant() switch
        {
            "TEXT" => "NVARCHAR(MAX)",
            "INTEGER" or "INT" => "INT",
            "REAL" => "FLOAT",
            "BLOB" => "VARBINARY(MAX)",
            _ => "NVARCHAR(MAX)"
        };
        var rest = m.Groups["rest"].Value;
        var notNull = rest.Contains("NOT NULL", StringComparison.OrdinalIgnoreCase);
        return $"IF COL_LENGTH('dbo.{table}', '{col}') IS NULL ALTER TABLE [{table}] ADD [{col}] {type}{(notNull ? " NOT NULL" : " NULL")};";
    }

    /// <summary>هل هذا الأمر أمر إضافة عمود بصيغة SQLite؟</summary>
    public static bool IsAddColumn(string sql) =>
        Regex.IsMatch(sql, "^\\s*ALTER\\s+TABLE\\s+.+?\\bADD\\s+(COLUMN\\s+)?[A-Za-z_\"\\[]", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(sql, @"\bADD\s+CONSTRAINT\b", RegexOptions.IgnoreCase);

    /// <summary>هل هذا الأمر أمر إنشاء جدول بصيغة SQLite؟</summary>
    public static bool IsCreateTable(string sql) =>
        Regex.IsMatch(sql, @"^\s*CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s", RegexOptions.IgnoreCase);

    /// <summary>يترجم أمر CREATE TABLE IF NOT EXISTS إلى صيغة SQL Server مع حماية «إن لم يوجد».</summary>
    public static string Translate(string sqliteSql)
    {
        if (!IsCreateTable(sqliteSql)) return sqliteSql;

        var m = Regex.Match(sqliteSql, @"^\s*CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+(?:""|\[)?([A-Za-z_][A-Za-z0-9_]*)(?:""|\])?\s*\((?<body>[\s\S]*)\)\s*;?\s*$",
            RegexOptions.IgnoreCase);
        if (!m.Success) return sqliteSql;

        var table = m.Groups[1].Value;
        var body = m.Groups["body"].Value;

        // اسم كل عمود يُقتبس [..] حتى لا يتعارض مع كلمات SQL Server المحجوزة (Percent، Key، …).
        // التقسيم بفواصل ثم اقتباس أول معرّف في كل جزء — يعمل سواء كان التعريف في سطر أو في سطر واحد.
        var parts = body.Split(',');
        for (var i = 0; i < parts.Length; i++)
            parts[i] = Regex.Replace(parts[i], @"^(\s*)([A-Za-z_][A-Za-z0-9_]*)(\s+)", "$1[$2]$3");
        body = string.Join(",", parts);

        // الأنواع
        // مفتاح نصي لا يقبل NVARCHAR(MAX) في SQL Server: يُقصر إلى 450.
        body = Regex.Replace(body, @"\bTEXT\s+NOT\s+NULL\s+PRIMARY\s+KEY\b", "NVARCHAR(450) NOT NULL PRIMARY KEY", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bTEXT\s+PRIMARY\s+KEY\b", "NVARCHAR(450) PRIMARY KEY", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bINTEGER\s+NOT\s+NULL\s+PRIMARY\s+KEY\s+AUTOINCREMENT\b", "INT NOT NULL IDENTITY(1,1) PRIMARY KEY", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bINTEGER\s+PRIMARY\s+KEY\s+AUTOINCREMENT\b", "INT IDENTITY(1,1) PRIMARY KEY", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bAUTOINCREMENT\b", "IDENTITY(1,1)", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bINTEGER\b", "INT", RegexOptions.IgnoreCase);
        // أعمدة تُستخدم مفاتيح/تواريخ لا بد أن تكون 450 لا MAX (MAX لا يصلح عمودًا في فهرس).
        body = Regex.Replace(body,
            @"\b(\[?)(Date|Code|Number|Name|Key|Status|Phone|Type|Token|Ref|Reference|Kind|Month|Category|Serial|Barcode|UserName|Email|Group|ShiftType|PayMethod|Method)(\]?\s+)TEXT\b",
            "$1$2$3NVARCHAR(450)", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bTEXT\b", "NVARCHAR(MAX)", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bREAL\b", "FLOAT", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"\bBLOB\b", "VARBINARY(MAX)", RegexOptions.IgnoreCase);
        // الاقتباس: "Name" ← [Name]
        body = Regex.Replace(body, @"""([A-Za-z_][A-Za-z0-9_]*)""", "[$1]");
        // القيم الافتراضية النصية بصيغة SQLite تُقبل كما هي في SQL Server عند اقتباسها بمفردات.

        var sb = new StringBuilder();
        sb.AppendLine($"IF OBJECT_ID(N'[dbo].[{table}]', N'U') IS NULL");
        sb.AppendLine("BEGIN");
        sb.AppendLine($"CREATE TABLE [dbo].[{table}] (");
        sb.AppendLine(body.Trim());
        sb.AppendLine(");");
        sb.AppendLine("END;");
        return sb.ToString();
    }
}
