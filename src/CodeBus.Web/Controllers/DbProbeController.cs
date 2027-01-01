// أداة تشخيص داخلية: لا تُبنى في نسخة الإنتاج إطلاقًا (أمر المالك ٢٦ ديسمبر).
// مسار ينفّذ ملف SQL على الحيّة يتجاوز الصلاحيات وسجل التدقيق.
#if DEBUG
using CodeBus.Core.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// فحص اتصال قاعدة SQL Server من داخل السيرفر نفسه (قرار المالك ٢٥ ديسمبر: الانتقال إلى SQL Server 2025).
/// لا يمسّ بيانات الحيّة: يفتح اتصالًا بسلسلة منفصلة في الإعداد (Database:ProbeConnectionString) وينفّذ
/// ثلاثة استعلامات قراءة فقط (الإصدار، اسم القاعدة، المستخدم). للمالك والمدير فقط.
/// </summary>
[Authorize(Roles = "Owner,Manager")]
public sealed class DbProbeController : Controller
{
    private readonly IConfiguration _config;
    private readonly IServiceProvider _services;

    public DbProbeController(IConfiguration config, IServiceProvider services)
    {
        _config = config;
        _services = services;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs))
            return Json(new { ok = false, step = "config", message = "Database:ProbeConnectionString غير مضبوط في appsettings." });

        try
        {
            await using var conn = new SqlConnection(cs);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT @@VERSION, DB_NAME(), SUSER_SNAME();";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return Json(new { ok = false, step = "read", message = "اتصل لكن بلا نتيجة." });
            return Json(new
            {
                ok = true,
                step = "connected",
                version = r.GetString(0).Split('\n')[0].Trim(),
                database = r.GetString(1),
                login = r.GetString(2)
            });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, step = "connect", message = ex.GetType().Name + ": " + ex.Message });
        }
    }

    /// <summary>
    /// يبني المخطط على SQL Server من داخل الموقع نفسه (EnsureCreated + قيود SQL Server + بذر الحسابات)،
    /// ثم يختبر: قراءة وكتابة في جدول مؤقت، ورفض القيود لمخالفة متعمدة داخل معاملة تُلغى.
    /// لا يمسّ قاعدة الحيّة العاملة (SQLite): كل اتصاله بسلسلة الفحص المنفصلة.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Setup(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs))
            return Json(new { ok = false, step = "config", message = "Database:ProbeConnectionString غير مضبوط." });

        var steps = new List<string>();
        try
        {
            var options = new DbContextOptionsBuilder<CodeBusDbContext>();
            DatabaseSetup.Configure(options, DbProvider.SqlServer, cs);
            await using var db = new CodeBusDbContext(options.Options);

            await DatabaseInitializer.InitializeAsync(db, ct);
            steps.Add("schema: EnsureCreated + قيود SQL Server + بذر الحسابات");

            var tables = await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo')")
                .SingleAsync(ct);
            steps.Add($"tables: {tables}");

            var accounts = await db.Accounts.CountAsync(ct);
            steps.Add($"accounts: {accounts}");

            // قراءة وكتابة في جدول مؤقت يُحذف فورًا (لا يمسّ جداول العمل).
            await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.__dbprobe','U') IS NULL CREATE TABLE dbo.__dbprobe (Id INT PRIMARY KEY, V INT NOT NULL);", ct);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM dbo.__dbprobe WHERE Id = 1; INSERT INTO dbo.__dbprobe (Id, V) VALUES (1, 42);", ct);
            var v = await db.Database.SqlQueryRaw<int>("SELECT V AS Value FROM dbo.__dbprobe WHERE Id = 1").SingleAsync(ct);
            steps.Add($"write/read: {(v == 42 ? "ok" : "خطأ")}");
            await db.Database.ExecuteSqlRawAsync("DROP TABLE dbo.__dbprobe;", ct);

            // القيود: تذكرة سارية مكررة يجب أن ترفضها القاعدة (داخل معاملة تُلغى دائمًا).
            var dupRejected = false;
            var idx = await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.indexes WHERE name = 'UX_Tickets_Trip_Seat_Active_Segment'")
                .SingleAsync(ct);
            var checks = await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.check_constraints WHERE name IN ('CK_Treasury_Amount_Positive','CK_JournalLine_One_Side')")
                .SingleAsync(ct);
            steps.Add($"unique index: {idx} · check constraints: {checks}");
            if (DatabaseInitializer.LastSqlServerConstraintErrors.Count > 0)
                steps.Add("init errors: " + string.Join(" || ", DatabaseInitializer.LastSqlServerConstraintErrors.Take(3)));

            if (idx == 0)
            {
                try
                {
                    await db.Database.ExecuteSqlRawAsync(
                        "CREATE UNIQUE INDEX UX_Tickets_Trip_Seat_Active_Segment ON [Tickets]([TripId],[SeatNumber],[BoardStationId],[AlightStationId]) WHERE [Status] = 1;", ct);
                    steps.Add("index: أُنشئ الآن مباشرة");
                }
                catch (Exception ex) { steps.Add("index error: " + ex.GetBaseException().Message); }
            }
            if (checks < 2)
            {
                foreach (var ddl in new[]
                         {
                             "ALTER TABLE [TreasuryTransactions] ADD CONSTRAINT CK_Treasury_Amount_Positive CHECK ([Amount] > 0);",
                             "ALTER TABLE [JournalLines] ADD CONSTRAINT CK_JournalLine_One_Side CHECK (([Debit] >= 0 AND [Credit] >= 0) AND (([Debit] > 0 AND [Credit] = 0) OR ([Credit] > 0 AND [Debit] = 0)));"
                         })
                {
                    try { await db.Database.ExecuteSqlRawAsync(ddl, ct); steps.Add("check ok: " + ddl[..40]); }
                    catch (Exception ex) { steps.Add("check error: " + ex.GetBaseException().Message); }
                }
            }

            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                try
                {
                    await db.Database.ExecuteSqlRawAsync(
                        "INSERT INTO [TreasuryTransactions] ([OccurredAtUtc],[Direction],[Amount],[Category],[Description],[UserId],[ReferenceNumber]) VALUES (SYSUTCDATETIME(), 1, 0, 'فحص', 'فحص قيد', 1, 'PROBE-0');", ct);
                }
                catch (Exception ex)
                {
                    dupRejected = ex.GetBaseException().Message.Contains("CK_Treasury_Amount_Positive", StringComparison.OrdinalIgnoreCase)
                                  || ex.GetBaseException().Message.Contains("CHECK", StringComparison.OrdinalIgnoreCase);
                }
                await tx.RollbackAsync(ct);
            }
            steps.Add($"constraint rejection: {(dupRejected ? "ok — القاعدة رفضت" : "لم ترفض (تحقق)")}");

            return Json(new { ok = true, step = "done", steps });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, step = "failed", message = ex.GetType().Name + ": " + ex.GetBaseException().Message, steps });
        }
    }

    /// <summary>أعداد صفوف كل جدول في قاعدة SQL Server — للمطابقة جدولًا بجدول قبل أي تبديل.</summary>
    [HttpGet]
    public async Task<IActionResult> Counts(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs))
            return Json(new { ok = false, message = "Database:ProbeConnectionString غير مضبوط." });
        try
        {
            await using var conn = new SqlConnection(cs);
            await conn.OpenAsync(ct);
            var names = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT s.name + '.' + t.name FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id ORDER BY 1;";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) names.Add(r.GetString(0));
            }
            var counts = new Dictionary<string, long>();
            foreach (var full in names)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT_BIG(*) FROM {full};";
                counts[full.Split('.')[1]] = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0L);
            }
            return Json(new { ok = true, total = counts.Count, counts });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, message = ex.GetBaseException().Message });
        }
    }

    /// <summary>
    /// ينشئ جداول الخدمات التي تُبنى عند أول استخدام (Shifts, AppSettings, UserGroups …) على SQL Server،
    /// باستدعاء دوال EnsureTable* للخدمات المسجّلة، ويرفع تقريرًا بالجداول التي أُنشئت والفرق.
    /// الهدف: مطابقة عدد الجداول مع ملف الحيّة قبل نقل البيانات.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ServiceTables(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs))
            return Json(new { ok = false, message = "Database:ProbeConnectionString غير مضبوط." });

        var options = new DbContextOptionsBuilder<CodeBusDbContext>();
        DatabaseSetup.Configure(options, DbProvider.SqlServer, cs);
        await using var probeDb = new CodeBusDbContext(options.Options);
        var created = new List<string>();
        var failed = new List<string>();

        foreach (var type in typeof(CodeBus.Core.Services.SettingsService).Assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract || type.Namespace != "CodeBus.Core.Services") continue;
            var methods = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                              .Where(m => m.Name.StartsWith("EnsureTable") && m.GetParameters().Length <= 1 && m.ReturnType == typeof(Task))
                              .ToList();
            if (methods.Count == 0) continue;
            object? svc = null;
            // مهم: نمرّر سياق SQL Server صراحةً، وإلا أخذت الخدمة سياق الحيّة (SQLite) وأنشأت الجداول هناك.
            try { svc = ActivatorUtilities.CreateInstance(_services, type, probeDb); }
            catch (Exception ex) { failed.Add(type.Name + ": " + ex.GetBaseException().Message); continue; }
            foreach (var m in methods)
            {
                try
                {
                    var args = m.GetParameters().Length == 1 ? new object?[] { ct } : Array.Empty<object?>();
                    await (Task)m.Invoke(svc, args)!;
                    created.Add(type.Name + "." + m.Name);
                }
                catch (Exception ex) { failed.Add(type.Name + "." + m.Name + ": " + ex.GetBaseException().Message); }
            }
        }

        // إصلاح نوعي: أعمدة صارت NVARCHAR(MAX) في إنشاء سابق ولم تصلح للفهرسة ⇒ تُقصر إلى 450 ويُعاد.
        if (failed.Count > 0)
        {
            try
            {
                await probeDb.Database.ExecuteSqlRawAsync("IF OBJECT_ID(N'dbo.ShiftPlans','U') IS NOT NULL ALTER TABLE [ShiftPlans] ALTER COLUMN [Date] NVARCHAR(450) NOT NULL;", ct);
                var shiftPlans = ActivatorUtilities.CreateInstance(_services, typeof(CodeBus.Core.Services.ShiftPlanService), probeDb);
                var m = typeof(CodeBus.Core.Services.ShiftPlanService).GetMethod("EnsureTablesAsync");
                if (m is not null) { await (Task)m.Invoke(shiftPlans, new object?[] { ct })!; created.Add("ShiftPlanService.EnsureTablesAsync (بعد إصلاح النوع)"); failed.RemoveAll(f => f.StartsWith("ShiftPlanService")); }
            }
            catch (Exception ex) { failed.Add("retry: " + ex.GetBaseException().Message); }
        }

        return Json(new { ok = failed.Count == 0, ran = created.Count, created, failed });
    }

    /// <summary>يجرّب ترجمة أمر إنشاء جدول من صيغة SQLite وتنفيذه على SQL Server، ويعيد النص المترجم وأي خطأ.</summary>
    [HttpGet]
    public async Task<IActionResult> TryDdl(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs))
            return Json(new { ok = false, message = "Database:ProbeConnectionString غير مضبوط." });

        const string sqliteDdl = @"CREATE TABLE IF NOT EXISTS Shifts (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, OfficeId INTEGER NOT NULL, UserId INTEGER NOT NULL, OpenedAtUtc TEXT NOT NULL, OpeningFloat TEXT NOT NULL, ClosedAtUtc TEXT NULL, DeclaredCash TEXT NULL, ExpectedCash TEXT NULL, Difference TEXT NULL, Reason TEXT NULL, IsOpen INTEGER NOT NULL DEFAULT 1, ClosedBy TEXT NULL, ReceivedBy TEXT NULL, Notes TEXT NULL, VoidedAtUtc TEXT NULL, VoidReason TEXT NULL, VoidBy TEXT NULL);";
        var translated = SqliteDdlOnSqlServerInterceptor.Rewrite(sqliteDdl);
        try
        {
            var options = new DbContextOptionsBuilder<CodeBusDbContext>();
            DatabaseSetup.Configure(options, DbProvider.SqlServer, cs);
            await using var db = new CodeBusDbContext(options.Options);
            await db.Database.ExecuteSqlRawAsync(sqliteDdl, ct);
            var n = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.tables WHERE name = 'Shifts'").SingleAsync(ct);
            return Json(new { ok = true, created = n, translated });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, message = ex.GetBaseException().Message, translated });
        }
    }

    /// <summary>
    /// ينفّذ ملف SQL موضوعًا بجوار التطبيق (نقل بيانات الحيّة إلى SQL Server). يقبل اسم الملف فقط،
    /// وينفّذ كل أمر على حِدة، ويعيد عدد الناجح وأول الأخطاء — لا يلمس قاعدة الحيّة العاملة.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> RunSqlFile([FromQuery] string name, CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs)) return Json(new { ok = false, message = "لا سلسلة فحص." });
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\'))
            return Json(new { ok = false, message = "اسم ملف غير صالح." });

        var path = System.IO.Path.Combine(AppContext.BaseDirectory, name);
        if (!System.IO.File.Exists(path)) return Json(new { ok = false, message = "الملف غير موجود: " + path });

        var lines = await System.IO.File.ReadAllLinesAsync(path, ct);
        var stmts = new List<string>();
        var sb = new System.Text.StringBuilder();
        foreach (var line in lines)
        {
            sb.AppendLine(line);
            var t = line.TrimEnd();
            if (t.EndsWith(";")) { stmts.Add(sb.ToString()); sb.Clear(); }
        }
        if (sb.ToString().Trim().Length > 0) stmts.Add(sb.ToString());

        var errors = new List<string>();
        var okCount = 0;
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync(ct);
        foreach (var stmt in stmts)
        {
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = stmt;
                cmd.CommandTimeout = 60;
                await cmd.ExecuteNonQueryAsync(ct);
                okCount++;
            }
            catch (Exception ex)
            {
                if (errors.Count < 40) errors.Add(ex.GetBaseException().Message.Split('\n')[0] + " | " + stmt[..Math.Min(120, stmt.Length)]);
            }
        }
        return Json(new { ok = errors.Count == 0, statements = stmts.Count, executed = okCount, errors });
    }

    /// <summary>أعمدة كل جدول في SQL Server — لمقارنتها بأعمدة ملف الحيّة وكشف أي انحراف في النموذج.</summary>
    [HttpGet]
    public async Task<IActionResult> Columns(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs)) return Json(new { ok = false, message = "لا سلسلة فحص." });
        try
        {
            await using var conn = new SqlConnection(cs);
            await conn.OpenAsync(ct);
            var map = new Dictionary<string, List<string>>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT t.name, c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id ORDER BY t.name, c.column_id;";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var t = r.GetString(0);
                if (!map.TryGetValue(t, out var list)) map[t] = list = new List<string>();
                list.Add(r.GetString(1));
            }
            return Json(new { ok = true, columns = map });
        }
        catch (Exception ex) { return Json(new { ok = false, message = ex.GetBaseException().Message }); }
    }

    /// <summary>يحذف كل جداول قاعدة الفحص (SQL Server) لإعادة بنائها من الصفر — لا يمسّ قاعدة الحيّة.</summary>
    [HttpGet]
    public async Task<IActionResult> DropAll(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs)) return Json(new { ok = false, message = "لا سلسلة فحص." });
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync(ct);
        var dropped = 0;
        var errors = new List<string>();
        foreach (var round in new[] { 1, 2, 3 })
        {
            var names = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo');";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) names.Add(r.GetString(0));
            }
            if (names.Count == 0) break;
            foreach (var n in names)
            {
                try
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.CommandText = $"DROP TABLE [dbo].[{n}];";
                    cmd.CommandTimeout = 60;
                    await cmd.ExecuteNonQueryAsync(ct);
                    dropped++;
                }
                catch (Exception ex) { if (errors.Count < 5) errors.Add(n + ": " + ex.GetBaseException().Message.Split('\n')[0]); }
            }
        }
        return Json(new { ok = errors.Count == 0, dropped, errors });
    }

    /// <summary>
    /// فحص دخان على SQL Server بنفس نموذج EF الذي يعمل عليه التطبيق: استعلامات قراءة تمثيلية
    /// (تذاكر، رحلات، قيود، خزينة، مستخدمون، مكاتب) — يُثبت أن الشاشات ستقرأ من القاعدة الجديدة.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Smoke(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs)) return Json(new { ok = false, message = "لا سلسلة فحص." });
        try
        {
            var options = new DbContextOptionsBuilder<CodeBusDbContext>();
            DatabaseSetup.Configure(options, DbProvider.SqlServer, cs);
            await using var db = new CodeBusDbContext(options.Options);

            var r = new Dictionary<string, object?>
            {
                ["tickets"] = await db.Tickets.CountAsync(ct),
                ["trips"] = await db.Trips.CountAsync(ct),
                ["journalLines"] = await db.JournalLines.CountAsync(ct),
                ["journalDebit"] = await db.JournalLines.SumAsync(l => (decimal?)l.Debit, ct) ?? 0m,
                ["journalCredit"] = await db.JournalLines.SumAsync(l => (decimal?)l.Credit, ct) ?? 0m,
                ["treasuryIn"] = await db.TreasuryTransactions.Where(t => t.Direction == CodeBus.Core.Domain.LedgerDirection.In).SumAsync(t => (decimal?)t.Amount, ct) ?? 0m,
                ["users"] = await db.Users.CountAsync(ct),
                ["offices"] = await db.Offices.CountAsync(ct),
                ["tripWithBus"] = await db.Trips.Include(t => t.Bus).CountAsync(ct),
                ["ticketJoin"] = await db.Tickets.Include(t => t.Trip).CountAsync(ct),
                ["auditLogs"] = await db.AuditLogs.CountAsync(ct)
            };
            return Json(new { ok = true, smoke = r });
        }
        catch (Exception ex) { return Json(new { ok = false, message = ex.GetBaseException().Message }); }
    }

    /// <summary>
    /// يشغّل استعلامات لوحة المعلومات نفسها على SQL Server، كل واحد على حِدة، ويعيد أي استثناء —
    /// لتشخيص فشل الصفحة الرئيسية (500) بلا سجلات على السيرفر وبلا تبديل الحيّة.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
    {
        var cs = _config["Database:ProbeConnectionString"];
        if (string.IsNullOrWhiteSpace(cs)) return Json(new { ok = false, message = "لا سلسلة فحص." });

        var options = new DbContextOptionsBuilder<CodeBusDbContext>();
        DatabaseSetup.Configure(options, DbProvider.SqlServer, cs);
        await using var db = new CodeBusDbContext(options.Options);
        var results = new Dictionary<string, string>();
        var clock = new CodeBus.Core.Services.SystemClock();

        async Task Run(string name, Func<Task> act)
        {
            try { await act(); results[name] = "ok"; }
            catch (Exception ex) { results[name] = ex.GetBaseException().GetType().Name + ": " + ex.GetBaseException().Message.Split('\n')[0]; }
        }

        var audit = new CodeBus.Core.Services.AuditService(db, clock);
        var treasury = new CodeBus.Core.Services.TreasuryService(db, clock, audit);
        var todayStart = DateTime.UtcNow.Date;
        var todayEnd = todayStart.AddDays(1);

        await Run("tripsToday", async () => { await db.Trips.CountAsync(t => t.DepartureAtUtc >= todayStart && t.DepartureAtUtc < todayEnd, ct); });
        await Run("ticketsToday", async () => { await db.Tickets.CountAsync(t => t.IssuedAtUtc >= todayStart && t.IssuedAtUtc < todayEnd, ct); });
        await Run("scheduledTrips", async () => { await db.Trips.CountAsync(t => t.Status == CodeBus.Core.Domain.TripStatus.Scheduled, ct); });
        await Run("treasuryBalance", async () => { await treasury.BalanceAsync(null, ct); });
        await Run("recentAudit", async () => { await audit.RecentAsync(8, ct); });
        await Run("expenses", async () => { await db.Expenses.Where(e => e.ReversedAtUtc == null).Select(e => e.Amount).ToListAsync(ct); });
        await Run("fuelLogs", async () => { await db.FuelLogs.Select(f => f.Id).ToListAsync(ct); });
        await Run("dueTickets", async () => { await db.Tickets.Where(t => t.PaidAmount < t.Price).Select(t => new { t.Price, t.PaidAmount }).ToListAsync(ct); });
        await Run("cancelled", async () => { await db.Tickets.Where(t => t.CancelledAtUtc != null).Select(t => t.CancelledByUserId).ToListAsync(ct); });
        await Run("agents", async () => { await new CodeBus.Core.Services.AgentService(db, clock, audit).ListAsync(ct); });
        var tripsSvc = new CodeBus.Core.Services.TripService(db, clock, audit);
        var ownerActor = new CodeBus.Core.Domain.Actor(1, "owner", CodeBus.Core.Domain.Role.Owner, "probe");
        await Run("upcoming", async () => { await tripsSvc.UpcomingAsync(6, ownerActor, ct); });
        await Run("soldCounts", async () => { var up = await tripsSvc.UpcomingAsync(6, ownerActor, ct); await tripsSvc.SoldCountsAsync(up.Select(t => t.Id), ct); });
        await Run("settings", async () => { await db.Database.SqlQueryRaw<string>("SELECT [Value] AS Value FROM [AppSettings] WHERE [Key] = 'sales.hold'").ToListAsync(ct); });

        var failed = results.Where(r => r.Value != "ok").ToList();
        return Json(new { ok = failed.Count == 0, results, failed });
    }
}

#endif
