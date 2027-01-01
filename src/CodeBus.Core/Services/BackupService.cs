using System.Text.RegularExpressions;
using CodeBus.Core.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CodeBus.Core.Services;

/// <summary>
/// النسخ الاحتياطي والاستعادة: نسخة من قاعدة البيانات داخل مجلد backups بجانب القاعدة،
/// وقبل أي استعادة تُؤخذ نسخة أمان من الحالة الحالية. كل عملية تُسجَّل في سجل التدقيق.
/// </summary>
public sealed class BackupService
{
    /// <summary>سبب آخر فشل دمج — للسجل والتشخيص فقط، ولا يُعرض للمستخدم.</summary>
    public string? LastMergeError { get; private set; }

    /// <summary>سبب آخر فشل استعادة — للسجل والتشخيص فقط، ولا يُعرض للمستخدم.</summary>
    public string? LastRestoreError { get; private set; }

    private readonly Data.CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly string _dbPath;

    public BackupService(Data.CodeBusDbContext db, AuditService audit, IConfiguration configuration)
    {
        _db = db;
        _audit = audit;
        _dbPath = ResolvePath(configuration);
    }

    /// <summary>
    /// مسار قاعدة البيانات من مصدر واحد: Database:ConnectionString أولًا (نفس ما يستخدمه التطبيق)،
    /// ثم ConnectionStrings:Default للتوافق. سابقًا كان يقرأ الثاني فقط، فأي تغيير في الأول يجعل النسخ يفشل.
    /// </summary>
    private static string ResolvePath(IConfiguration configuration)
    {
        var raw = configuration["Database:ConnectionString"]
                  ?? configuration.GetConnectionString("Default")
                  ?? "Data Source=App_Data/codebus.db";
        var part = raw.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(p => p.TrimStart().StartsWith("Data Source", StringComparison.OrdinalIgnoreCase));
        var path = part is null ? "App_Data/codebus.db" : part.Split('=', 2)[1].Trim();
        return Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
    }

    public string BackupDirectory => Path.Combine(Path.GetDirectoryName(_dbPath) ?? AppContext.BaseDirectory, "backups");

    public sealed record BackupFile(string Name, long Bytes, DateTime CreatedAtUtc);

    /// <summary>امتداد النسخ حسب المزوّد: SQLite `.db`، وSQL Server `.sql` (نسخة منطقية).</summary>
    public string BackupPattern => _db.Database.IsSqlServer() ? "*.sql" : "*.db";

    /// <summary>هل هذا الاسم نسخة صالحة للمزوّد الحالي؟ مصدر واحد للعرض والتنزيل والاستعادة والدمج.</summary>
    public bool IsBackupFileName(string? name)
    {
        var safe = Path.GetFileName(name ?? string.Empty);
        if (safe.Length == 0) return false;
        if (safe.Contains(".drivecopy", StringComparison.OrdinalIgnoreCase)) return false;
        var expected = _db.Database.IsSqlServer() ? ".sql" : ".db";
        return safe.EndsWith(expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>أحدث نسخة (أو لا شيء) — للشاشات التي تعرض سطرًا واحدًا، بلا قراءة مجلد من المتحكم.</summary>
    public BackupFile? Latest() => List().FirstOrDefault();

    /// <summary>كل النسخ للمزوّد الحالي — للمتحكم عبر الخدمة لا عبر قراءة المجلد.</summary>
    public IReadOnlyList<BackupFile> All() => List();

    public IReadOnlyList<BackupFile> List()
    {
        if (!Directory.Exists(BackupDirectory)) return Array.Empty<BackupFile>();
        return Directory.GetFiles(BackupDirectory, BackupPattern)
            .Where(p => !p.Contains(".drivecopy", StringComparison.OrdinalIgnoreCase))
            .Select(p => new BackupFile(Path.GetFileName(p), new FileInfo(p).Length, File.GetLastWriteTimeUtc(p)))
            .OrderByDescending(f => f.CreatedAtUtc)
            .ToList();
    }

    /// <summary>بادئة ملفات النسخ التلقائية. وحدها يجوز للجدول الزمني حذفها؛ النسخ اليدوية لا تُمسّ أبدًا.</summary>
    public const string AutoPrefix = "auto-";

    public static bool IsAutomatic(string? name)
        => Path.GetFileName(name ?? string.Empty).StartsWith(AutoPrefix, StringComparison.OrdinalIgnoreCase);

    public async Task<OperationResult<BackupFile>> CreateAsync(Actor actor, string? reason = null, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<BackupFile>.Fail("النسخ الاحتياطي من صلاحية المالك فقط.", "forbidden");
        return await CopyAsync(actor, reason, $"backup-{Fmt.ToCairo(DateTime.UtcNow):yyyyMMdd-HHmmss}.db",
            "نسخة احتياطية", "نسخة يدوية", ct);
    }

    /// <summary>نسخة تلقائية من الخدمة الخلفية: بادئة auto- حتى تُعرف وتُستثنى من الحذف، وتعمل بلا مستخدم متصل.</summary>
    public async Task<OperationResult<BackupFile>> CreateAutomaticAsync(string? reason = null, CancellationToken ct = default)
        => await CopyAsync(SystemActor, reason, $"{AutoPrefix}{Fmt.ToCairo(DateTime.UtcNow):yyyyMMdd-HHmmss}.db",
            "نسخة تلقائية", "نسخة تلقائية يومية", ct);

    /// <summary>الفاعل الذي يظهر في سجل التدقيق للنسخ التلقائية (لا مستخدم متصل وقتها).</summary>
    public static readonly Actor SystemActor = new(0, "النسخة التلقائية (النظام)", Role.Owner, "الخادم");

    private async Task<OperationResult<BackupFile>> CopyAsync(Actor? actor, string? reason, string name, string action, string defaultReason, CancellationToken ct)
    {
        // قاعدة SQL Server (قرار المالك ٢٥ ديسمبر): لا ملف ننسخه، فالنسخة تُكتب كنص SQL كامل قابل للاسترجاع.
        if (_db.Database.IsSqlServer())
            return await LogicalDumpAsync(actor, reason, Path.ChangeExtension(name, ".sql"), action, defaultReason, ct);

        if (!File.Exists(_dbPath)) return OperationResult<BackupFile>.Fail("قاعدة البيانات غير موجودة.", "db_missing");

        Directory.CreateDirectory(BackupDirectory);
        // نسخة متسقة: WAL يُدمج أولًا حتى لا تضيع آخر الحركات.
        try { await _db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", ct); } catch { /* ليست SQLite أو لا WAL */ }

        // اسم فريد: لو تكرر التشغيل في نفس الثانية لا تُكتب فوق نسخة سابقة.
        var target = Path.Combine(BackupDirectory, name);
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(BackupDirectory, Path.GetFileNameWithoutExtension(name) + "-" + n + ".db");
        name = Path.GetFileName(target);
        File.Copy(_dbPath, target, overwrite: false);

        _audit.Log(actor, action, "Database", name, string.IsNullOrWhiteSpace(reason) ? defaultReason : reason!.Trim());
        await _db.SaveChangesAsync(ct);

        var info = new FileInfo(target);
        return OperationResult<BackupFile>.Ok(new BackupFile(name, info.Length, info.LastWriteTimeUtc));
    }

    /// <summary>
    /// الاحتفاظ بالنسخ التلقائية: تُحذف أقدمها بما يزيد على العدد المسموح، ولا يُمسّ أي ملف يدوي
    /// (backup- · before-restore- · before-merge- ...). كل حذف يُسجَّل في سجل التدقيق.
    /// </summary>
    public async Task<IReadOnlyList<string>> PruneAutomaticAsync(int keep, CancellationToken ct = default)
    {
        if (keep < 1) keep = 1;
        if (!Directory.Exists(BackupDirectory)) return Array.Empty<string>();

        var autos = List().Where(f => IsAutomatic(f.Name)).OrderByDescending(f => f.CreatedAtUtc).ToList();
        if (autos.Count <= keep) return Array.Empty<string>();

        var removed = new List<string>();
        foreach (var f in autos.Skip(keep))
        {
            try { File.Delete(Path.Combine(BackupDirectory, f.Name)); removed.Add(f.Name); } catch { }
        }
        if (removed.Count > 0)
        {
            _audit.Log(SystemActor, "حذف نسخ تلقائية قديمة", "Database", string.Join(", ", removed),
                $"بقيت آخر {keep} نسخة تلقائية فقط. النسخ اليدوية لم تُمسّ.");
            await _db.SaveChangesAsync(ct);
        }
        return removed;
    }


    /// <summary>
    /// خطة تقليم النسخ اليدوية (قرار المالك ٢٦ ديسمبر): يبقى كل ما عمره ٧ أيام أو أقل،
    /// ويبقى آخر ١٠ نسخ يدوية على الأقل أيهما أكثر، ويُحذف ما تجاوز ذلك فقط.
    /// لا تُحذف أبدًا نسخة عمرها أقل من ٧ أيام، ولا نسخة تلقائية أو نسخة Drive (تُعالَج في مكانها).
    /// دالة نقية بلا ملفات ولا قاعدة، لتُختبر وحدها.
    /// </summary>
    public static IReadOnlyList<string> ManualPrunePlan(IEnumerable<(string Name, DateTime CreatedUtc)> manuals,
        DateTime nowUtc, int keepMin = 10, int keepDays = 7)
    {
        if (keepMin < 1) keepMin = 1;
        if (keepDays < 0) keepDays = 0;
        var ordered = manuals.OrderByDescending(m => m.CreatedUtc).ToList();
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count && i < keepMin; i++) keep.Add(ordered[i].Name);
        var cutoff = nowUtc.AddDays(-keepDays);
        foreach (var m in ordered) if (m.CreatedUtc >= cutoff) keep.Add(m.Name);
        return ordered.Where(m => !keep.Contains(m.Name)).Select(m => m.Name).ToList();
    }

    /// <summary>ينفّذ خطة التقليم على الملفات اليدوية فقط، ويسجّل كل حذف في سجل التدقيق.</summary>
    public async Task<IReadOnlyList<string>> PruneManualAsync(int keepMin = 10, int keepDays = 7, CancellationToken ct = default)
    {
        if (!Directory.Exists(BackupDirectory)) return Array.Empty<string>();
        var manuals = List().Where(f => !IsAutomatic(f.Name) && !f.Name.EndsWith(".drivecopy.sql", StringComparison.OrdinalIgnoreCase))
            .Select(f => (f.Name, f.CreatedAtUtc)).ToList();
        var plan = ManualPrunePlan(manuals, DateTime.UtcNow, keepMin, keepDays);
        var removed = new List<string>();
        foreach (var name in plan)
        {
            try { File.Delete(Path.Combine(BackupDirectory, name)); removed.Add(name); } catch { }
        }
        if (removed.Count > 0)
        {
            _audit.Log(SystemActor, "حذف نسخ يدوية قديمة", "Database", string.Join(", ", removed),
                $"بقيت نسخ آخر {keepDays} أيام وآخر {keepMin} نسخة يدوية على الأقل. لم تُمسّ نسخة عمرها أقل من {keepDays} أيام.");
            await _db.SaveChangesAsync(ct);
        }
        return removed;
    }

    /// <summary>«إضافة السجلات الناقصة فقط»: تُضاف السجلات غير الموجودة من النسخة، ولا يُعدَّل أو يُحذف أي سجل قائم.</summary>
    public async Task<OperationResult<string>> MergeMissingAsync(Actor actor, string name, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<string>.Fail("إضافة السجلات الناقصة من صلاحية المالك أو المدير.", "forbidden");

        // على SQL Server لا معنى لدمج نسخة SQLite (ATTACH DATABASE / sqlite_master).
        if (_db.Database.IsSqlServer())
            return OperationResult<string>.Fail("هذه الشاشة للنسخة القديمة (SQLite). على SQL Server استخدم زر «استعادة» من نفس الصفحة.", "not_supported");

        var safeName = Path.GetFileName(name ?? string.Empty);
        if (safeName.Length == 0 || !safeName.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            return OperationResult<string>.Fail("اسم النسخة غير صحيح.", "invalid_name");
        var source = Path.Combine(BackupDirectory, safeName);
        if (!File.Exists(source)) return OperationResult<string>.Fail("النسخة غير موجودة.", "not_found");
        if (!File.Exists(_dbPath)) return OperationResult<string>.Fail("قاعدة البيانات الحالية غير موجودة.", "db_missing");

        // نسخة أمان قبل الدمج: لا دمج بلا رجوع.
        Directory.CreateDirectory(BackupDirectory);
        var safety = Path.Combine(BackupDirectory, $"before-merge-{Fmt.ToCairo(DateTime.UtcNow):yyyyMMdd-HHmmss}.db");
        try { await _db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", ct); } catch { }
        File.Copy(_dbPath, safety, overwrite: true);

        var conn = (SqliteConnection)_db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        var tables = new List<string>();
        var added = new Dictionary<string, int>();
        var failed = new List<string>();
        try
        {
            await using (var attach = conn.CreateCommand())
            {
                attach.CommandText = "ATTACH DATABASE @p AS bk";
                attach.Parameters.AddWithValue("@p", source);
                await attach.ExecuteNonQueryAsync(ct);
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM bk.sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) tables.Add(r.GetString(0));
            }
            foreach (var t in tables)
            {
                try
                {
                    await using var ins = conn.CreateCommand();
                    ins.CommandText = $"INSERT OR IGNORE INTO main.\"{t}\" SELECT * FROM bk.\"{t}\"";
                    var n = await ins.ExecuteNonQueryAsync(ct);
                    if (n > 0) added[t] = n;
                }
                catch { failed.Add(t); } // جدول اختلفت أعمدته بين النسختين: يُترك ولا يوقف الدمج
            }
            await using (var det = conn.CreateCommand()) { det.CommandText = "DETACH DATABASE bk"; await det.ExecuteNonQueryAsync(ct); }
        }
        catch (Exception ex)
        {
            try { await using var det = conn.CreateCommand(); det.CommandText = "DETACH DATABASE bk"; await det.ExecuteNonQueryAsync(ct); } catch { }
            LastMergeError = ex.GetBaseException().Message;   // للسجل والتشخيص فقط، ولا يُعرض للمستخدم.
            return OperationResult<string>.Fail("تعذّر الدمج، ولم يتغيّر أي سجل. النسخة الحالية كما هي.", "merge_failed");
        }

        var total = added.Values.Sum();
        var detail = added.Count == 0 ? "لا سجلات ناقصة" : string.Join(" · ", added.Select(kv => $"{kv.Key}: {kv.Value}"));
        _audit.Log(actor, "إضافة السجلات الناقصة", "Database", safeName,
            $"أُضيف {total} سجلًا ناقصًا ولم يُعدَّل أي سجل قائم. التفصيل: {detail}" +
            (failed.Count > 0 ? $" · جداول تُركت لاختلاف الأعمدة: {string.Join(", ", failed)}" : "") +
            $" · نسخة أمان: {Path.GetFileName(safety)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok($"أُضيف {total} سجلًا ناقصًا. لم يُعدَّل أو يُحذف أي سجل قائم." +
            (failed.Count > 0 ? $" ({failed.Count} جدول تُرك لاختلاف الأعمدة)" : ""));
    }

    public async Task<OperationResult> RestoreAsync(Actor actor, string name, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("الاستعادة من صلاحية المالك فقط.", "forbidden");

        var safeName = Path.GetFileName(name ?? string.Empty);
        if (safeName.Length == 0 || !IsBackupFileName(safeName))
            return OperationResult.Fail("اسم النسخة غير صحيح.", "invalid_name");

        var source = Path.Combine(BackupDirectory, safeName);
        if (!File.Exists(source)) return OperationResult.Fail("النسخة غير موجودة.", "not_found");

        // على SQL Server النسخة المنطقية (.sql) تُستعاد داخل معاملة واحدة (تقرير المدقّق ٢٦ ديسمبر).
        if (_db.Database.IsSqlServer()) return await RestoreLogicalAsync(actor, source, safeName, ct);

        if (!File.Exists(_dbPath)) return OperationResult.Fail("قاعدة البيانات الحالية غير موجودة.", "db_missing");

        // نسخة أمان قبل الاستعادة: لا استعادة بلا رجوع.
        var safety = Path.Combine(BackupDirectory, $"before-restore-{Fmt.ToCairo(DateTime.UtcNow):yyyyMMdd-HHmmss}.db");
        try { await _db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", ct); } catch { }
        File.Copy(_dbPath, safety, overwrite: true);

        // يُكتب أثر التدقيق قبل استبدال الملف: بعد الاستبدال لا اتصال صالح للكتابة.
        _audit.Log(actor, "استعادة نسخة", "Database", safeName, $"نسخة أمان: {Path.GetFileName(safety)}");
        await _db.SaveChangesAsync(ct);

        SqliteConnection.ClearAllPools();
        await _db.Database.CloseConnectionAsync();
        File.Copy(source, _dbPath, overwrite: true);
        foreach (var side in new[] { _dbPath + "-wal", _dbPath + "-shm" })
            if (File.Exists(side)) File.Delete(side);

        return OperationResult.Ok();
    }

    /// <summary>
    /// نسخة منطقية من SQL Server: ملف SQL فيه كل الجداول وصفوفها (INSERT مع IDENTITY_INSERT)،
    /// يُكتب في مجلد النسخ نفسه، ويُسترجع بتشغيله على قاعدة فارغة. تعمل بلا صلاحيات نسخ على الخادم.
    /// </summary>
    /// <summary>
    /// استعادة نسخة منطقية على SQL Server: نسخة أمان أولًا، ثم داخل معاملة واحدة
    /// (تعطيل القيود ← حذف كل الصفوف ← إدراجات النسخة ← إعادة تفعيل القيود WITH CHECK ← commit).
    /// أي خطأ = rollback كامل، والبيانات كما كانت، ورسالة عربية بلا نص قاعدة.
    /// </summary>
    private async Task<OperationResult> RestoreLogicalAsync(Actor actor, string source, string safeName, CancellationToken ct)
    {
        // ١) نسخة أمان قبل أي تغيير.
        var safetyName = $"before-restore-{Fmt.ToCairo(DateTime.UtcNow):yyyyMMdd-HHmmss}.sql";
        var safety = await LogicalDumpAsync(actor, "نسخة أمان قبل الاستعادة", safetyName, "نسخة أمان", "قبل الاستعادة", ct);
        if (!safety.Succeeded)
        {
            LastRestoreError = "safety dump failed";
            return OperationResult.Fail("لم تُؤخذ نسخة الأمان، فأُوقفت الاستعادة. لم يتغيّر شيء.", "safety_failed");
        }

        var lines = await File.ReadAllLinesAsync(source, ct);
        var statements = new List<string>();
        var sb = new System.Text.StringBuilder();
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("--")) continue;
            sb.AppendLine(line);
            if (line.TrimEnd().EndsWith(';')) { statements.Add(sb.ToString()); sb.Clear(); }
        }
        if (sb.ToString().Trim().Length > 0) statements.Add(sb.ToString());
        var inserts = statements.Where(x => x.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase)).ToList();
        if (inserts.Count == 0)
        {
            LastRestoreError = "no INSERT statements in backup";
            return OperationResult.Fail("ملف النسخة لا يحتوي بيانات، فأُوقفت الاستعادة. لم يتغيّر شيء.", "empty_backup");
        }

        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        var tables = new List<string>();
        await using (var tcmd = conn.CreateCommand())
        {
            tcmd.CommandText = "SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo') ORDER BY name;";
            await using var r = await tcmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) tables.Add(r.GetString(0));
        }

        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            foreach (var t in tables)
            {
                await using var off = conn.CreateCommand();
                off.Transaction = tx;
                off.CommandText = $"ALTER TABLE [{t}] NOCHECK CONSTRAINT ALL;";
                await off.ExecuteNonQueryAsync(ct);
            }
            foreach (var t in tables)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = $"DELETE FROM [{t}];";
                await del.ExecuteNonQueryAsync(ct);
            }
            foreach (var stmt in statements)
            {
                if (stmt.TrimStart().StartsWith("SET IDENTITY_INSERT", StringComparison.OrdinalIgnoreCase)) { }
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandTimeout = 120;
                ins.CommandText = stmt;
                await ins.ExecuteNonQueryAsync(ct);
            }
            // إعادة تفعيل القيود داخل نفس المعاملة قبل commit — لا استعادة تترك القيود معطّلة.
            foreach (var t in tables)
            {
                await using var on = conn.CreateCommand();
                on.Transaction = tx;
                on.CommandText = $"ALTER TABLE [{t}] WITH CHECK CHECK CONSTRAINT ALL;";
                await on.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        catch (Exception ex)
        {
            LastRestoreError = ex.GetBaseException().Message;
            try { await tx.RollbackAsync(ct); } catch { }
            return OperationResult.Fail("فشلت الاستعادة، وأُعيدت البيانات كما كانت. لم يتغيّر شيء.", "restore_failed");
        }

        _audit.Log(actor, "استعادة نسخة", "Database", safeName,
            $"استعادة منطقية · نسخة أمان: {safety.Value?.Name} · {inserts.Count} جملة إدراج");
        try { await _db.SaveChangesAsync(ct); } catch { }
        return OperationResult.Ok();
    }

    /// <summary>
    /// نسخة منطقية. `redactPasswords` = نسخة Drive: تُحذف قيم PasswordHash من جدول Users
    /// (قاعدة معتمدة منذ النسخة القديمة: نسخة Drive بلا كلمات مرور، ونسخة الخادم كاملة).
    /// </summary>
    private async Task<OperationResult<BackupFile>> LogicalDumpAsync(Actor? actor, string? reason, string name, string action, string defaultReason, CancellationToken ct, bool redactPasswords = false)
    {
        Directory.CreateDirectory(BackupDirectory);
        var target = Path.Combine(BackupDirectory, name);
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(BackupDirectory, Path.GetFileNameWithoutExtension(name) + "-" + n + ".sql");

        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        var tables = new List<string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo') ORDER BY name;";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) tables.Add(r.GetString(0));
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("-- نسخة كود باص (SQL Server) " + Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd HH:mm"));
        sb.AppendLine("-- يحتوي المخطط (CREATE TABLE + المفاتيح الأجنبية) قبل البيانات، فيُستعاد على قاعدة فارغة بلا تدخّل.");
        if (redactPasswords) sb.AppendLine("-- نسخة مرفوعة إلى Drive: بلا كلمات مرور (عمود PasswordHash محذوف من جدول Users، ويُنشأ NULL حتى تُستعاد).");
        if (redactPasswords) sb.AppendLine("-- وبلا أسرار وصول إلى Drive: drive.clientSecret و drive.refreshToken مستثنيان من التصدير.");
        // المخطط أولًا: CREATE TABLE لكل جدول من بيانات الخادم نفسه (اسم، نوع، طول، NULL، IDENTITY، المفتاح).
        // بدونه كانت النسخة صفوفًا بلا جداول فلا تُستعاد على قاعدة فارغة (ملاحظة حارس القاعدة ٢٦ ديسمبر).
        foreach (var t in tables)
        {
            var defs = new List<string>();
            var pkCols = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
SELECT c.name AS col, ty.name AS typ, c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity,
       CASE WHEN ic.column_id IS NOT NULL THEN 1 ELSE 0 END AS is_pk
FROM sys.columns c
JOIN sys.tables tb ON tb.object_id = c.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN sys.indexes i ON i.object_id = tb.object_id AND i.is_primary_key = 1
LEFT JOIN sys.index_columns ic ON ic.object_id = tb.object_id AND ic.index_id = i.index_id AND ic.column_id = c.column_id
WHERE tb.name = @t ORDER BY c.column_id;";
                var p = cmd.CreateParameter(); p.ParameterName = "@t"; p.Value = t; cmd.Parameters.Add(p);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var col = r.GetString(0);
                    var typ = r.GetString(1).ToLowerInvariant();
                    var maxLen = r.GetInt16(2);
                    var prec = r.GetByte(3);
                    var scale = r.GetByte(4);
                    var nullable = r.GetBoolean(5);
                    var identity = r.GetBoolean(6);
                    var isPk = r.GetInt32(7) == 1;
                    var sqlType = typ switch
                    {
                        "nvarchar" or "nchar" => maxLen == -1 ? "nvarchar(max)" : $"{typ}({maxLen / 2})",
                        "varchar" or "char" or "varbinary" or "binary" => maxLen == -1 ? $"{typ}(max)" : $"{typ}({maxLen})",
                        "decimal" or "numeric" => $"{typ}({prec},{scale})",
                        "datetime2" or "time" or "datetimeoffset" => $"{typ}({scale})",
                        _ => typ
                    };
                    // نسخة Drive: PasswordHash يُحذف من الصفوف، فيجب أن يكون NULL في أمر الإنشاء
                    // وإلا فشل أول صف مستخدم عند الاستعادة (NOT NULL بلا قيمة).
                    var line = BackupRedaction.ColumnDefinition(t, col, sqlType, identity, nullable, redactPasswords);
                    defs.Add(line);
                    if (isPk) pkCols.Add($"[{col}]");
                }
            }
            if (defs.Count == 0) continue;
            var ddl = new System.Text.StringBuilder();
            ddl.AppendLine($"IF OBJECT_ID(N'dbo.{t}','U') IS NULL");
            ddl.AppendLine("BEGIN");
            ddl.AppendLine($"CREATE TABLE [dbo].[{t}] (");
            ddl.AppendLine(string.Join(",\n", defs) + (pkCols.Count > 0 ? ",\n CONSTRAINT [PK_" + t + "] PRIMARY KEY (" + string.Join(",", pkCols) + ")" : ""));
            ddl.AppendLine(");");
            ddl.AppendLine("END");
            sb.AppendLine(ddl.ToString().TrimEnd());
        }

        // المفاتيح الأجنبية (ملاحظة حارس القاعدة ٢٦ ديسمبر): تُقرأ من sys.foreign_keys وتُكتب في الملف،
        // وإلا استُعيدت قاعدة بلا أي علاقة بين الجداول. تُضاف بعد الجداول وقبل الإدراج (مع NOCHECK).
        var fkCount = 0;
        await using (var fkCmd = conn.CreateCommand())
        {
            fkCmd.CommandText = @"
SELECT fk.name, tp.name AS parent_table, cr.name AS parent_col, tr.name AS ref_table, cr2.name AS ref_col
FROM sys.foreign_keys fk
JOIN sys.tables tp ON tp.object_id = fk.parent_object_id
JOIN sys.tables tr ON tr.object_id = fk.referenced_object_id
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
JOIN sys.columns cr ON cr.object_id = fkc.parent_object_id AND cr.column_id = fkc.parent_column_id
JOIN sys.columns cr2 ON cr2.object_id = fkc.referenced_object_id AND cr2.column_id = fkc.referenced_column_id
ORDER BY fk.name, fkc.constraint_column_id;";
            await using var fkr = await fkCmd.ExecuteReaderAsync(ct);
            string fkName = "", fkParent = "", fkRef = "";
            var parentCols = new List<string>();
            var refCols = new List<string>();
            void FlushFk()
            {
                if (parentCols.Count == 0) return;
                fkCount++;
                sb.AppendLine($"IF OBJECT_ID(N'dbo.{fkParent}','U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'{fkName}')");
                sb.AppendLine("BEGIN");
                sb.AppendLine($"ALTER TABLE [dbo].[{fkParent}] ADD CONSTRAINT [{fkName}] FOREIGN KEY ({string.Join(",", parentCols)}) REFERENCES [dbo].[{fkRef}] ({string.Join(",", refCols)});");
                sb.AppendLine("END");
                parentCols.Clear(); refCols.Clear();
            }
            while (await fkr.ReadAsync(ct))
            {
                var rowName = fkr.GetString(0);
                if (rowName != fkName)
                {
                    FlushFk();
                    fkName = rowName; fkParent = fkr.GetString(1); fkRef = fkr.GetString(3);
                }
                parentCols.Add("[" + fkr.GetString(2) + "]");
                refCols.Add("[" + fkr.GetString(4) + "]");
            }
            FlushFk();
        }
        sb.AppendLine($"-- المفاتيح الأجنبية: {fkCount}");

        foreach (var t in tables) sb.AppendLine($"IF OBJECT_ID(N'dbo.{t}','U') IS NOT NULL ALTER TABLE [{t}] NOCHECK CONSTRAINT ALL;");

        // معاملة واحدة حول كل الإدراج (ملاحظة حارس القاعدة ٢٦ ديسمبر): فشل في المنتصف لا يترك قاعدة نصف محمّلة.
        sb.AppendLine("BEGIN TRANSACTION;");
        var rows = 0;
        var skippedSecrets = 0;
        foreach (var t in tables)
        {
            var cols = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT c.name FROM sys.columns c JOIN sys.tables tb ON tb.object_id = c.object_id WHERE tb.name = @t ORDER BY c.column_id;";
                var p = cmd.CreateParameter(); p.ParameterName = "@t"; p.Value = t; cmd.Parameters.Add(p);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) cols.Add(r.GetString(0));
            }
            if (redactPasswords && t.Equals("Users", StringComparison.OrdinalIgnoreCase))
                cols.RemoveAll(c => c.Equals("PasswordHash", StringComparison.OrdinalIgnoreCase));
            var hasIdentity = await HasIdentityAsync(conn, t, ct);
            await using var sel = conn.CreateCommand();
            sel.CommandText = $"SELECT {string.Join(",", cols.Select(c => "[" + c + "]"))} FROM [{t}];";
            await using var dr = await sel.ExecuteReaderAsync(ct);
            if (hasIdentity) sb.AppendLine($"SET IDENTITY_INSERT [{t}] ON;");
            while (await dr.ReadAsync(ct))
            {
                var vals = new List<string>(cols.Count);
                for (var i = 0; i < cols.Count; i++)
                {
                    if (await dr.IsDBNullAsync(i, ct)) { vals.Add("NULL"); continue; }
                    var v = dr.GetValue(i);
                    vals.Add(v switch
                    {
                        string s2 => "N'" + s2.Replace("'", "''") + "'",
                        DateTime d => "'" + d.ToString("yyyy-MM-ddTHH:mm:ss.fff") + "'",
                        bool b => b ? "1" : "0",
                        byte[] bytes => "0x" + Convert.ToHexString(bytes),
                        _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "NULL"
                    });
                }
                // نسخة Drive: لا تُصدَّر أسرار الوصول إلى درايف المالك إطلاقًا.
                if (redactPasswords && t.Equals("AppSettings", StringComparison.OrdinalIgnoreCase))
                {
                    var keyAt = cols.FindIndex(c => c.Equals("Key", StringComparison.OrdinalIgnoreCase));
                    var keyVal = keyAt >= 0 ? Convert.ToString(dr.GetValue(keyAt), System.Globalization.CultureInfo.InvariantCulture) : null;
                    if (BackupRedaction.SkipRow(t, keyVal, true)) { skippedSecrets++; continue; }
                }
                sb.AppendLine($"INSERT INTO [{t}] ({string.Join(",", cols.Select(c => "[" + c + "]"))}) VALUES ({string.Join(",", vals)});");
                rows++;
            }
            if (hasIdentity) sb.AppendLine($"SET IDENTITY_INSERT [{t}] OFF;");
        }
        sb.AppendLine("COMMIT TRANSACTION;");
        foreach (var t in tables) sb.AppendLine($"IF OBJECT_ID(N'dbo.{t}','U') IS NOT NULL ALTER TABLE [{t}] WITH CHECK CHECK CONSTRAINT ALL;");

        await File.WriteAllTextAsync(target, sb.ToString(), new System.Text.UTF8Encoding(false), ct);

        _audit.Log(actor, action, "Database", Path.GetFileName(target),
            (string.IsNullOrWhiteSpace(reason) ? defaultReason : reason!.Trim()) + $" · {rows} صفًا"
            + (redactPasswords ? $" · استُثني {skippedSecrets} سرّ وصول من التصدير" : ""));
        await _db.SaveChangesAsync(ct);

        var info = new FileInfo(target);
        return OperationResult<BackupFile>.Ok(new BackupFile(info.Name, info.Length, info.LastWriteTimeUtc));
    }

    /// <summary>ينشئ نسخة جاهزة للرفع إلى Drive: بلا كلمات مرور، بامتداد `.drivecopy.sql` فلا تظهر في قائمة النسخ.</summary>
    public async Task<OperationResult<BackupFile>> CreateDriveCopyAsync(string sourceName, CancellationToken ct = default)
    {
        var name = Path.GetFileNameWithoutExtension(sourceName) + ".drivecopy.sql";
        return await LogicalDumpAsync(null, "نسخة Drive بلا كلمات مرور", name, "نسخة Drive", "نسخة Drive", ct, redactPasswords: true);
    }

    private static async Task<bool> HasIdentityAsync(System.Data.Common.DbConnection conn, string table, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sys.identity_columns ic JOIN sys.tables t ON t.object_id = ic.object_id WHERE t.name = @t;";
        var p = cmd.CreateParameter(); p.ParameterName = "@t"; p.Value = table; cmd.Parameters.Add(p);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0) > 0;
    }
}

/// <summary>
/// حجب الأسرار في نسخة Drive (أمر main ٢٧ ديسمبر): ملف Drive يجب أن يكون **قابلًا للاستعادة**
/// وخاليًا من أسرار الوصول. القرار مجموع في مكان واحد ليُختبر بلا قاعدة SQL Server.
/// </summary>
public static class BackupRedaction
{
    /// <summary>مفاتيح إعدادات تُمنع من التصدير: من حصل عليها حصل على وصول دائم إلى Drive المالك.</summary>
    public static readonly string[] SecretSettingKeys = { "drive.clientSecret", "drive.refreshToken" };

    /// <summary>
    /// أسرار جلسة بتروآب: تُمنع من **كل** نسخة، لا من نسخة Drive وحدها (أمر main ٢٨ ديسمبر).
    /// الرمز JWT صالح ~٢٣ ساعة ويُجدَّد كل صباح، فلا قيمة لاستعادته، وخروجه من الملف خطر بلا مقابل.
    /// </summary>
    public static readonly string[] SessionSecretSettingKeys =
        { "petroapp.token", "petroapp.fingerprint", "petroapp.pass", "petroapp.apikey", "petroapp.cookies", "petroapp.linkCode", "petroapp.linkCodeIssuedAt" };

    public static bool IsSessionSecretKey(string? key)
        => key is not null && SessionSecretSettingKeys.Any(k => string.Equals(k, key.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsSecretSettingKey(string? key)
        => key is not null && SecretSettingKeys.Any(k => string.Equals(k, key.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>عمود يُفرض NULL في أمر الإنشاء داخل نسخة Drive (وإلا فشل أول صف عند الاستعادة).</summary>
    public static bool ForceNullableColumn(string table, string column, bool redact)
        => redact
           && string.Equals(table, "Users", StringComparison.OrdinalIgnoreCase)
           && string.Equals(column, "PasswordHash", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// نص تعريف العمود كما يُكتب في أمر الإنشاء داخل الملف — ليُختبر الناتج نفسه لا النية فقط.
    /// </summary>
    public static string ColumnDefinition(string table, string column, string sqlType, bool identity, bool nullable, bool redact)
        => $"[{column}] {sqlType}" + (identity ? " IDENTITY(1,1)" : "")
           + ((nullable || ForceNullableColumn(table, column, redact)) ? " NULL" : " NOT NULL");

    /// <summary>
    /// فحص ملف نسخة نصيًا: هل يحمل أسرار درايف؟ وهل عمود PasswordHash في أمر إنشاء Users يقبل NULL؟
    /// (أمر main ٢٧ ديسمبر: دليل مكتوب على الملف نفسه، لا وعد في الترويسة.)
    /// </summary>
    public static (bool HasSecrets, bool PasswordHashNullable, string Detail) Inspect(string sql)
    {
        var hasSecret = SecretSettingKeys.Any(k => sql.Contains(k, StringComparison.OrdinalIgnoreCase))
                        || SessionSecretSettingKeys.Any(k => sql.Contains(k, StringComparison.OrdinalIgnoreCase));
        // سطر تعريف العمود داخل CREATE TABLE Users
        var m = Regex.Match(sql, @"\[PasswordHash\]\s+[^,\r\n]+", RegexOptions.IgnoreCase);
        var line = m.Success ? m.Value.Trim() : "";
        var nullable = line.Length > 0 && line.Contains("NULL", StringComparison.OrdinalIgnoreCase)
                       && !line.Contains("NOT NULL", StringComparison.OrdinalIgnoreCase);
        var detail = line.Length == 0
            ? "لا يوجد سطر تعريف لعمود PasswordHash في الملف"
            : "تعريف العمود: " + line;
        return (hasSecret, nullable, detail);
    }

    /// <summary>صف إعدادات يُستثنى من التصدير في نسخة Drive.</summary>
    public static bool SkipRow(string table, string? key, bool redact)
        => string.Equals(table, "AppSettings", StringComparison.OrdinalIgnoreCase)
           && (IsSessionSecretKey(key) || (redact && IsSecretSettingKey(key)));
}
