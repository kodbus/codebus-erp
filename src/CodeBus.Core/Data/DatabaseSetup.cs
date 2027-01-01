using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;

namespace CodeBus.Core.Data;

public enum DbProvider { Sqlite, SqlServer, Postgres }

/// <summary>
/// اختيار قاعدة البيانات من appsettings فقط، بلا تغيير كود:
/// Database:Provider = Sqlite | SqlServer | Postgres
/// Database:ConnectionString = نص الاتصال المناسب.
/// </summary>
public static class DatabaseSetup
{
    public static DbProvider ReadProvider(IConfiguration configuration)
    {
        var raw = configuration["Database:Provider"] ?? "Sqlite";
        return raw.Trim().ToLowerInvariant() switch
        {
            "sqlite" => DbProvider.Sqlite,
            "sqlserver" or "mssql" or "sql server" => DbProvider.SqlServer,
            "postgres" or "postgresql" or "npgsql" => DbProvider.Postgres,
            _ => throw new InvalidOperationException(
                $"قيمة Database:Provider غير معروفة: '{raw}'. القيم المقبولة: Sqlite أو SqlServer أو Postgres.")
        };
    }

    public static string ReadConnectionString(IConfiguration configuration)
    {
        var provider = ReadProvider(configuration);
        var cs = configuration["Database:ConnectionString"];
        if (string.IsNullOrWhiteSpace(cs))
        {
            cs = provider switch
            {
                DbProvider.Sqlite => "Data Source=codebus.db",
                DbProvider.SqlServer => "Server=(localdb)\\MSSQLLocalDB;Database=CodeBus;Trusted_Connection=True;TrustServerCertificate=True",
                _ => "Host=localhost;Database=codebus;Username=postgres;Password=postgres"
            };
        }
        return cs;
    }

    public static void Configure(DbContextOptionsBuilder options, DbProvider provider, string connectionString)
    {
        switch (provider)
        {
            case DbProvider.Sqlite:
                // أمر main ٢٥ ديسمبر: ملف SQLite واحد على استضافة مشتركة ⇒ WAL ومهلة انتظار عند القفل.
                options.UseSqlite(NormalizeSqlite(connectionString));
                options.AddInterceptors(new CountingInterceptor());
                options.AddInterceptors(new SqlitePragmaInterceptor());
                break;
            case DbProvider.SqlServer:
                // عطل ٢٦ ديسمبر (مرجع 5F2801E1): استراتيجية إعادة المحاولة في SQL Server ترفض المعاملات
                // التي تبدأها الخدمة (BeginTransactionAsync) فتفشل كل عملية بيع أو إلغاء. أُلغيت إعادة
                // المحاولة التلقائية هنا، والخدمات تتولى إعادة المحاولة بنفسها عند تعارض الأقفال.
                options.UseSqlServer(connectionString);
                options.AddInterceptors(new CountingInterceptor());
                // قرار المالك ٢٥ ديسمبر: الخدمات تنشئ جداولها بصيغة SQLite؛ هذا المُعترِض يترجمها لحظة التنفيذ
                // على SQL Server، ويتخطى أوامر SQLite الخاصة (PRAGMA / ALTER ADD COLUMN) لأن المخطط يأتي من النموذج.
                options.AddInterceptors(new SqliteDdlOnSqlServerInterceptor());
                break;
            case DbProvider.Postgres:
                options.UseNpgsql(connectionString, o => o.EnableRetryOnFailure(3));
                break;
            default:
                throw new InvalidOperationException("مزوّد قاعدة البيانات غير مدعوم.");
        }
    }

    /// <summary>نضيف مهلة انتظار حتى لا يفشل الطلب فورًا عند تزاحم الكتابة على ملف SQLite.</summary>
    private static string NormalizeSqlite(string connectionString)
    {
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString);
        if (builder.DefaultTimeout <= 0) builder.DefaultTimeout = 30;
        builder.Pooling = true;
        return builder.ToString();
    }
}

/// <summary>
/// يضبط براغمات SQLite على كل اتصال: WAL (قراءة لا تحجب الكتابة)، انتظار ١٠ ثوانٍ عند القفل
/// بدل الفشل الفوري، ومزامنة NORMAL (أسرع وأآمن مع WAL). أمر main ٢٥ ديسمبر.
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    public const int BusyTimeoutMs = 10000;

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        Apply(connection);
        base.ConnectionOpened(connection, eventData);
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(connection, cancellationToken);
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
    }

    private static void Apply(DbConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = Pragmas;
        cmd.ExecuteNonQuery();
    }

    private static async Task ApplyAsync(DbConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = Pragmas;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static readonly string Pragmas =
        "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=" + BusyTimeoutMs + "; PRAGMA synchronous=NORMAL;";
}

/// <summary>
/// على SQL Server: يترجم أي «CREATE TABLE IF NOT EXISTS» بصيغة SQLite إلى صيغة SQL Server قبل التنفيذ،
/// ويتخطى أوامر SQLite التي لا معنى لها هناك (PRAGMA، ALTER TABLE ... ADD COLUMN بصيغة SQLite)
/// لأن الأعمدة والجداول تأتي من نموذج EF الذي يبنيه EnsureCreated. كل تعديل يُكتب في السجل بصوت مسموع.
/// </summary>
public sealed class SqliteDdlOnSqlServerInterceptor : DbCommandInterceptor
{
    /// <summary>
    /// أوامر البناء (CREATE TABLE / CREATE INDEX / ALTER ADD COLUMN) التي نجحت مرة في هذا التشغيل.
    /// الخدمات تطلب «أنشئ الجدول إن لم يكن موجودًا» في كل نداء (٢٣ خدمة، ١٤١ موضع نداء)، وعلى SQL Server
    /// كل طلب من هذه يذهب إلى قاعدة البيانات كدفعة DDL كاملة مع أقفال مخطط — وكان ذلك يكلّف صفحة
    /// تقرير المطابقة أكثر من عشرين ثانية عند أول فتح. البناء يحتاج مرة واحدة في عمر العملية،
    /// و«DatabaseInitializer» يبني المخطط أصلًا عند الإقلاع؛ فالنداءات التالية تُتخطّى بلا قاعدة بيانات.
    /// لا تُعلَّم الدفعة إلا بعد نجاحها فعلًا (في Executed)، فإن فشلت تُعاد المحاولة كالسابق.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> DoneDdl
        = new(StringComparer.Ordinal);

    /// <summary>عدد أوامر البناء التي تُخطّيت في هذا التشغيل (للقياس في شاشة صحة الشاشات).</summary>
    public static long SkippedDdlCount;

    private static bool IsDdl(string sql)
        => SqliteToSqlServerDdl.IsCreateTable(sql) || SqliteToSqlServerDdl.IsCreateIndex(sql)
           || (SqliteToSqlServerDdl.IsAddColumn(sql) && !sql.Contains("ADD CONSTRAINT", StringComparison.OrdinalIgnoreCase));

    private static bool AlreadyDone(string rewritten) => DoneDdl.ContainsKey(rewritten);

    private static void MarkDone(string rewritten)
    {
        if (DoneDdl.Count > 4000) DoneDdl.Clear();
        DoneDdl.TryAdd(rewritten, 1);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        var rewritten = Rewrite(command.CommandText);
        if (IsDdl(command.CommandText) && AlreadyDone(rewritten))
        {
            System.Threading.Interlocked.Increment(ref SkippedDdlCount);
            command.CommandText = "SELECT 1;";
            return base.ReaderExecuting(command, eventData, result);
        }
        command.CommandText = rewritten;
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        var rewritten = Rewrite(command.CommandText);
        if (IsDdl(command.CommandText) && AlreadyDone(rewritten))
        {
            System.Threading.Interlocked.Increment(ref SkippedDdlCount);
            command.CommandText = "SELECT 1;";
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
        command.CommandText = rewritten;
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        var rewritten = Rewrite(command.CommandText);
        if (IsDdl(command.CommandText) && AlreadyDone(rewritten))
        {
            System.Threading.Interlocked.Increment(ref SkippedDdlCount);
            return InterceptionResult<int>.SuppressWithResult(0);
        }
        command.CommandText = rewritten;
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var rewritten = Rewrite(command.CommandText);
        if (IsDdl(command.CommandText) && AlreadyDone(rewritten))
        {
            System.Threading.Interlocked.Increment(ref SkippedDdlCount);
            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
        }
        command.CommandText = rewritten;
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        if (IsDdl(command.CommandText)) MarkDone(command.CommandText);
        return base.NonQueryExecuted(command, eventData, result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (IsDdl(command.CommandText)) MarkDone(command.CommandText);
        return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        if (IsDdl(command.CommandText)) MarkDone(command.CommandText);
        return base.ReaderExecuted(command, eventData, result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (IsDdl(command.CommandText)) MarkDone(command.CommandText);
        return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    /// <summary>الترجمة نفسها، مكشوفة للاختبار بلا قاعدة بيانات.</summary>
    public static string Rewrite(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return sql;
        if (SqliteToSqlServerDdl.IsCreateTable(sql)) return SqliteToSqlServerDdl.Translate(sql);
        if (SqliteToSqlServerDdl.IsCreateIndex(sql)) return SqliteToSqlServerDdl.TranslateIndex(sql);

        // أوامر SQLite التي لا تُنفَّذ على SQL Server: PRAGMA، وALTER TABLE ADD COLUMN بصيغة SQLite.
        if (sql.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase))
            return "SELECT 1;";
        if (SqliteToSqlServerDdl.IsAddColumn(sql) && !sql.Contains("ADD CONSTRAINT", StringComparison.OrdinalIgnoreCase))
            return SqliteToSqlServerDdl.TranslateAddColumn(sql);
        return sql;
    }
}
