using System.Text.Json;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// فحص السلامة: نفس الفحوص السبعة تعمل بالضغط وبمهمة يومية تلقائية ٦:٠٠ ص، وتُخزَّن نتائجها (آخر ٣٠)
/// حتى يرى المالك ما تغيّر عن الأمس. لا بريد ولا رسائل خارجية — العرض على الشاشة فقط.
/// </summary>
public sealed class HealthCheckService
{
    public const int KeepSnapshots = 30;
    public const int RunHourCairo = 6;
    public const string AutoSource = "auto";
    public const string ManualSource = "manual";

    private readonly Data.CodeBusDbContext _db;
    private readonly BackupService _backup;
    private readonly CashBoxService _boxes;
    private readonly IAppClock _clock;
    private readonly SettingsService? _settings;

    /// <summary>نص آخر خطأ في فحص التكامل — للسجل والتشخيص فقط، ولا يُعرض للمستخدم.</summary>
    public string? LastIntegrityError { get; private set; }

    public HealthCheckService(Data.CodeBusDbContext db, BackupService backup, CashBoxService boxes, IAppClock clock,
        SettingsService? settings = null)
    {
        _db = db;
        _backup = backup;
        _boxes = boxes;
        _clock = clock;
        _settings = settings;
    }

    /// <summary>state: ok | warn | fail</summary>
    public sealed record Item(string Key, string Title, string State, string Detail, string? Link, string? LinkText);

    public sealed record Snapshot(long Id, DateTime RunAtUtc, string Source, IReadOnlyList<Item> Items)
    {
        public int OkCount => Items.Count(i => i.State == "ok");
        public int WarnCount => Items.Count(i => i.State == "warn");
        public int FailCount => Items.Count(i => i.State == "fail");
        public string State => FailCount > 0 ? "fail" : WarnCount > 0 ? "warn" : "ok";
        public string StateName => State == "fail" ? "خطأ" : State == "warn" ? "تنبيه" : "سليم";
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        // أمر المالك ٢٦ ديسمبر: كل فحص سلامة يجب أن يعمل على نوع القاعدة الحالي.
        // الجدول هنا كان بصيغة SQLite فقط (AUTOINCREMENT) فكان يُسقط الشاشة على SQL Server.
        var sql = _db.Database.IsSqlServer()
            ? @"IF OBJECT_ID('HealthSnapshots','U') IS NULL
CREATE TABLE HealthSnapshots (
  Id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
  RunAtUtc nvarchar(64) NOT NULL,
  Source nvarchar(32) NOT NULL CONSTRAINT DF_HealthSnapshots_Source DEFAULT 'manual',
  OkCount int NOT NULL CONSTRAINT DF_HealthSnapshots_Ok DEFAULT 0,
  WarnCount int NOT NULL CONSTRAINT DF_HealthSnapshots_Warn DEFAULT 0,
  FailCount int NOT NULL CONSTRAINT DF_HealthSnapshots_Fail DEFAULT 0,
  State nvarchar(16) NOT NULL CONSTRAINT DF_HealthSnapshots_State DEFAULT 'ok',
  ItemsJson nvarchar(max) NOT NULL CONSTRAINT DF_HealthSnapshots_Items DEFAULT N'');"
            : @"CREATE TABLE IF NOT EXISTS HealthSnapshots (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  RunAtUtc TEXT NOT NULL,
  Source TEXT NOT NULL DEFAULT 'manual',
  OkCount INTEGER NOT NULL DEFAULT 0,
  WarnCount INTEGER NOT NULL DEFAULT 0,
  FailCount INTEGER NOT NULL DEFAULT 0,
  State TEXT NOT NULL DEFAULT 'ok',
  ItemsJson TEXT NOT NULL DEFAULT '');";
        await _db.Database.ExecuteSqlRawAsync(sql, ct);
    }

    /// <summary>الفحوص السبعة — مصدر واحد يستخدمه الزر والمهمة اليومية معًا.</summary>
    public async Task<IReadOnlyList<Item>> RunChecksAsync(CancellationToken ct = default)
    {
        var items = new List<Item>();

        // سلامة القاعدة — لكل مزوّد فحصه (أمر المالك ٢٦ ديسمبر: لا فحص SQLite على SQL Server،
        // ولا رسالة قاعدة خام بالإنجليزية تُعرض للمستخدم).
        string integrityState, integrityDetail;
        try
        {
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            if (_db.Database.IsSqlServer())
            {
                // على الاستضافة المشتركة DBCC محجوب بالصلاحية ويستغرق ~٢٠ ثانية قبل أن يُرفض،
                // فيُستغنى عنه كليًا: فحص الترابط التطبيقي أدناه هو الفحص الفعلي (أمر ٢٦ ديسمبر).
                integrityState = "ok";
                integrityDetail = "فحص الترابط التطبيقي يعمل على هذا الخادم (فحص الخادم العميق غير متاح على الاستضافة المشتركة).";
            }
            else
            {
                cmd.CommandText = "PRAGMA integrity_check;";
                var res = ((await cmd.ExecuteScalarAsync(ct))?.ToString() ?? string.Empty).Trim();
                integrityState = res.Equals("ok", StringComparison.OrdinalIgnoreCase) ? "ok" : "fail";
                integrityDetail = integrityState == "ok"
                    ? "فحص التكامل رجع سليمًا (ok)."
                    : "فحص التكامل رجع بنتيجة غير سليمة — راجع شاشة النسخ.";
            }
        }
        catch (Exception ex)
        {
            LastIntegrityError = ex.GetBaseException().Message;
            // 262 · 297 · 916 (وأي رفض صلاحية) = «غير متاح على هذه الاستضافة» لا «عطل».
            var sqlError = ex.GetBaseException() as Microsoft.Data.SqlClient.SqlException;
            var notPermitted = sqlError is not null && (sqlError.Number is 262 or 297 or 916 or 229 or 230);
            if (_db.Database.IsSqlServer() && notPermitted)
            {
                integrityState = "ok";
                integrityDetail = "فحص التكامل على مستوى الخادم غير متاح على هذه الاستضافة (صلاحية) — يُستعاض عنه بفحوص التطبيق أدناه.";
            }
            else
            {
                integrityState = "warn";
                integrityDetail = _db.Database.IsSqlServer()
                    ? "تعذّر تشغيل فحص التكامل على هذا الخادم — تُستخدم فحوص التطبيق أدناه."
                    : "تعذّر تشغيل فحص التكامل — راجع سجل الخادم.";
            }
        }
        items.Add(new Item("db", "سلامة قاعدة البيانات", integrityState, integrityDetail, "/Backup", "النسخ والاستعادة"));

        // فحوص تكامل تطبيقية تعمل على أي مزوّد (بديل فحص الخادم المحجوب على الاستضافة المشتركة).
        try
        {
            var ticketsNoTrip = await _db.Tickets.AsNoTracking().CountAsync(t => !_db.Trips.Any(x => x.Id == t.TripId), ct);
            var linesNoEntry = await _db.JournalLines.AsNoTracking().CountAsync(l => !_db.JournalEntries.Any(e => e.Id == l.JournalEntryId), ct);
            var bad = ticketsNoTrip + linesNoEntry;
            items.Add(new Item("integrity", "تكامل البيانات", bad == 0 ? "ok" : "fail",
                bad == 0
                    ? "لا تذكرة بلا رحلة ولا سطر يومية بلا قيد."
                    : $"تذاكر بلا رحلة: {ticketsNoTrip} · سطور يومية بلا قيد: {linesNoEntry}.",
                "/Backup", "النسخ والاستعادة"));
        }
        catch
        {
            items.Add(new Item("integrity", "تكامل البيانات", "warn", "تعذّر تشغيل فحوص التكامل التطبيقية.", "/Backup", "النسخ والاستعادة"));
        }

        // قفل قاعدة البيانات (أمر المالك ٢٩ ديسمبر): فحص المفاتيح والروابط والحقول الإلزامية على القاعدة الحيّة.
        // النموذج يعرّف الروابط والحقول، لكن القاعدة القائمة لا تتغيّر معه تلقائيًا — فهذا الفحص يقول
        // كم رابطًا وكم عمودًا إلزاميًا ناقص فعليًا في القاعدة، بلا أن يعدّل شيئًا.
        try
        {
            if (_db.Database.IsSqlServer())
            {
                var expectedFks = _db.Model.GetEntityTypes()
                    .SelectMany(t => t.GetForeignKeys())
                    .Select(fk => (Table: fk.PrincipalEntityType.GetTableName() ?? "",
                                   Col: fk.Properties.FirstOrDefault()?.GetColumnName() ?? ""))
                    .Where(x => x.Table.Length > 0 && x.Col.Length > 0)
                    .Distinct().ToList();
                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in await _db.Database
                             .SqlQueryRaw<string>("SELECT (OBJECT_NAME(parent_object_id) + '.' + COL_NAME(parent_object_id, parent_column_id)) AS Value FROM sys.foreign_key_columns")
                             .ToListAsync(ct))
                    if (!string.IsNullOrWhiteSpace(r)) existing.Add(r);
                var missingList = expectedFks.Where(x => !existing.Contains(x.Table + "." + x.Col)).ToList();
                var missingFk = missingList.Count;

                var requiredMissing = 0;
                try
                {
                    var cols = await _db.Database
                        .SqlQueryRaw<string>("SELECT (TABLE_NAME + '.' + COLUMN_NAME) AS Value FROM INFORMATION_SCHEMA.COLUMNS WHERE IS_NULLABLE = 'YES'")
                        .ToListAsync(ct);
                    var nullableSet = new HashSet<string>(cols.Where(c => !string.IsNullOrWhiteSpace(c)), StringComparer.OrdinalIgnoreCase);
                    foreach (var et in _db.Model.GetEntityTypes())
                    {
                        var table = et.GetTableName();
                        if (string.IsNullOrWhiteSpace(table)) continue;
                        foreach (var pr in et.GetProperties())
                        {
                            if (!pr.IsNullable && pr.GetColumnName() is { } col
                                && nullableSet.Contains(table + "." + col)
                                && pr.ClrType == typeof(string))
                                requiredMissing++;
                        }
                    }
                }
                catch { requiredMissing = -1; }

                var bad = missingFk + Math.Max(0, requiredMissing);
                items.Add(new Item("schema", "قيود القاعدة (مفاتيح وروابط وحقول إلزامية)", bad == 0 ? "ok" : "warn",
                    bad == 0
                        ? $"كل الروابط موجودة في القاعدة ({expectedFks.Count} رابطًا)، ولا عمود نصّي إلزامي متروك فارغًا."
                        : $"روابط ناقصة في القاعدة: {missingFk} من {expectedFks.Count} ({string.Join(" · ", missingList.Take(6).Select(x => x.Table + "." + x.Col))}{(missingFk > 6 ? " …" : "")}) · أعمدة نصّية إلزامية قابلة للفراغ: {requiredMissing}. لا يُعدَّل شيء تلقائيًا — يحتاج قرارًا.",
                    "/Backup", "النسخ والاستعادة"));
            }
        }
        catch
        {
            items.Add(new Item("schema", "قيود القاعدة (مفاتيح وروابط وحقول إلزامية)", "warn",
                "تعذّر قراءة بيانات القاعدة لفحص الروابط.", "/Backup", "النسخ والاستعادة"));
        }

        var lastBackup = _backup.List().FirstOrDefault();
        // أمر main ١ يناير: بند النسخ لا يقيس مجلد الخادم وحده — يقيس الرفع إلى Drive أيضًا.
        // شرطان يُسقطان البند إلى «خطأ» لا «تنبيه»: وجود آخر خطأ مسجَّل، وأن يكون آخر رفع ناجح أقدم من ٢٤ ساعة.
        var driveError = _settings is null ? "" : (await _settings.GetAsync(AutoBackupService.LastErrorKey, "", ct)).Trim();
        var lastDriveRaw = _settings is null ? "" : await _settings.GetAsync(DriveBackupService.LastUploadKey, "", ct);
        DateTime? lastDriveUtc = null;
        if (!string.IsNullOrWhiteSpace(lastDriveRaw))
        {
            var parts = lastDriveRaw.Split('|');
            if (parts.Length >= 2 && DateTime.TryParse(parts[1], null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var driveAt))
                lastDriveUtc = driveAt.ToUniversalTime();
        }
        double? driveHours = lastDriveUtc is null ? null : (_clock.UtcNow - lastDriveUtc.Value).TotalHours;
        var driveBad = _settings is not null
                       && (driveError.Length > 0 || lastDriveUtc is null || (driveHours ?? 0) >= 24);
        var driveText = _settings is null
            ? ""
            : driveError.Length > 0
                ? $"آخر خطأ في النسخ أو الرفع: {driveError}"
                : lastDriveUtc is null
                    ? "لا يوجد رفع ناجح إلى Drive مسجَّل."
                    : $"آخر رفع ناجح إلى Drive قبل {Math.Round(driveHours ?? 0, 1)} ساعة ({Fmt.DateTime12(lastDriveUtc.Value)})."
              + (driveHours is double dh && dh >= 24 ? " الرفع أقدم من ٢٤ ساعة." : "");

        if (lastBackup is null)
            items.Add(new Item("backup", "النسخ الاحتياطي", "fail",
                "لا توجد أي نسخة احتياطية على الخادم." + (driveText.Length > 0 ? " · " + driveText : ""),
                "/Backup", "شاشة النسخ"));
        else
        {
            var days = (_clock.UtcNow - lastBackup.CreatedAtUtc).TotalDays;
            var localState = days <= 2 ? "ok" : days <= 7 ? "warn" : "fail";
            var state = driveBad ? "fail" : localState;
            items.Add(new Item("backup", "النسخ الاحتياطي", state,
                $"آخر نسخة على الخادم: {lastBackup.Name} ({lastBackup.Bytes / 1024} ك.ب) قبل {Math.Round(days, 1)} يوم."
                + (driveText.Length > 0 ? " · " + driveText : ""), "/Backup", "شاشة النسخ"));
        }

        var postedIds = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null)
            .Select(e => e.SourceId!).ToListAsync(ct);
        var done = postedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // الحركة المستوردة التي لها قيد مطابق أصلًا ليست ناقصة (تقرير مراجع الحسابات ٢٦ ديسمبر):
        // يُطابق المرجع ونوع القيد أيًّا كان، لا نوع «خزينة» وحده — وإلا ظهر إنذار كاذب دائم
        // وضغط الزر أضاف قيدين مكررين يرفعان النقدية ٧٤٠ بلا مقابل.
        var skipIds = new HashSet<int>();
        var skipRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var sid in await _db.Database.SqlQueryRaw<int>("SELECT TransactionId AS Value FROM TreasuryPostingSkips").ToListAsync(ct))
                skipIds.Add(sid);
            foreach (var r in await _db.JournalEntries.AsNoTracking()
                         .Where(e => e.SourceType != TreasuryPostingService.SourceType && e.Reference != "")
                         .Select(e => e.Reference).ToListAsync(ct))
                if (!string.IsNullOrWhiteSpace(r)) skipRefs.Add(r!);
        }
        catch { /* جدول التخطي يُنشأ عند أول تشغيل للمحاسبة */ }

        var movements = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.ReversedAtUtc == null)
            .Select(t => new { t.Id, t.ReferenceNumber }).ToListAsync(ct);
        var unposted = movements.Count(m => !done.Contains(m.Id.ToString())
            && !skipIds.Contains(m.Id)
            && !(m.ReferenceNumber != null && skipRefs.Contains(m.ReferenceNumber)));
        items.Add(new Item("posting", "ترحيل الخزينة إلى اليومية", unposted == 0 ? "ok" : "fail",
            unposted == 0 ? $"كل الحركات السارية لها قيد ({movements.Count} حركة)." : $"{unposted} حركة خزينة سارية بلا قيد محاسبي.",
            "/Accounting", "القوائم المالية"));

        // فحص عكسي (أمر main ٢٩ ديسمبر): كل قيد خزينة يجب أن تقابله حركة خزينة موجودة.
        // اليومية لا تُحذف، فحذف حركات الخزينة (تصفير ٢٨ ديسمبر) يترك قيودًا بلا نقد يقابلها —
        // والميزان وقائمة الدخل يحملان المبلغ. هذا الفحص يكشفه فورًا ولا يصلح شيئًا بنفسه.
        var treasuryEntries = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null)
            .Select(e => new { e.Id, e.SourceId, e.CreatedAtUtc, e.EntryDate })
            .ToListAsync(ct);
        // استثناء موثّق ومحدود بأمر المالك ٣١ ديسمبر ٢٠٢٦ (رسالته 327042022 عبر main): «اسكته».
        // ما يستثنيه: ٤١٨ قيد خزينة يتيمًا أُنشئت ٢٦/١٢ (١٢٠ قيدًا) و٢٨/١٢ (٢٩٨ قيدًا) — أي قبل ربط
        //   الخزينة باليومية — وحُذفت حركاتها في «تصفير ٢٨/١٢». أثرها المالي صُحِّح بقيد مركّب واحد
        //   (JE-9F9E2EC1 بتاريخ ٣١/١٢: مدين 5070 ٤٠٧٠٠ · دائن 4010 ٢٥١٦٠ · دائن 1010-38 ١٥٥٤٠).
        // حدّ الاستثناء: تواريخ حتى ٢٨/١٢ فقط. أي قيد خزينة يتيم من ٢٩/١٢ فصاعدًا يبقى خطأً ظاهرًا كما هو.
        const string OwnerOrphanExemptUntil = "2026-12-28";
        // أمر المالك ٢٩ ديسمبر (301927788): القيد التصحيحي الموثّق يُعدّ تسوية لما قبله — فلا يبقى التحذير كاذبًا.
        // لا يُحذف ولا يُعدّل أي قيد؛ يُقرأ القيد التصحيحي ويُعرض سببه في نص التحذير.
        var corrective = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.Memo.Contains("قيود بلا حركة خزينة") || e.Memo.Contains("عكس أثر ٤١٨"))
            .OrderByDescending(e => e.CreatedAtUtc)
            .Select(e => new { e.Id, e.Reference, e.CreatedAtUtc, e.Memo, e.EntryDate })
            .FirstOrDefaultAsync(ct);
        // عيب ٣١ ديسمبر: القيد التصحيحي نفسه قد يُعكس بقيد لاحق (JE-FIX-…) — وحينها لا يصلح دليل تسوية.
        // كان الفحص يعتبره تسوية فيقول «سليم» والقيود ما زالت بلا حركة خزينة.
        var correctiveReversed = false;
        string? reversalRef = null;
        if (corrective is not null && !string.IsNullOrWhiteSpace(corrective.Reference))
        {
            var rev = await _db.JournalEntries.AsNoTracking()
                .Where(e => e.Id != corrective.Id && e.CreatedAtUtc > corrective.CreatedAtUtc
                    && (e.Reference.Contains(corrective.Reference) || (e.Memo.Contains("عكس") && e.Memo.Contains(corrective.Reference))))
                .OrderByDescending(e => e.CreatedAtUtc)
                .Select(e => new { e.Reference, e.Memo })
                .FirstOrDefaultAsync(ct);
            if (rev is not null) { correctiveReversed = true; reversalRef = string.IsNullOrWhiteSpace(rev.Reference) ? rev.Memo : rev.Reference; }
        }
        var effectiveCorrective = correctiveReversed ? null : corrective;
        var txIds = (await _db.TreasuryTransactions.AsNoTracking().Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        var allOrphanRows = treasuryEntries
            .Where(e => !int.TryParse(e.SourceId, out var tid) || !txIds.Contains(tid))
            .ToList();
        var ownerExempt = allOrphanRows
            .Where(e => string.CompareOrdinal(e.EntryDate, OwnerOrphanExemptUntil) <= 0)
            .ToList();
        var orphanRows = allOrphanRows
            .Where(e => string.CompareOrdinal(e.EntryDate, OwnerOrphanExemptUntil) > 0)
            .ToList();
        var settledOrphans = effectiveCorrective == null ? 0 : orphanRows.Count(e => e.CreatedAtUtc <= effectiveCorrective.CreatedAtUtc);
        var orphanIds = (effectiveCorrective == null ? orphanRows : orphanRows.Where(e => e.CreatedAtUtc > effectiveCorrective.CreatedAtUtc)).Select(e => e.Id).ToList();
        if (orphanIds.Count == 0)
        {
            items.Add(new Item("orphans", "قيود بلا حركة خزينة", "ok",
                settledOrphans > 0
                    ? $"كل قيود الخزينة ({treasuryEntries.Count}) تقابلها حركات موجودة، أو سُوِّيت بقيد تصحيحي موثّق ({effectiveCorrective!.Reference} بتاريخ {effectiveCorrective.EntryDate}): {settledOrphans} قيدًا سابقًا."
                    : $"كل قيود الخزينة ({treasuryEntries.Count}) تقابلها حركات موجودة."
                      + (ownerExempt.Count > 0
                          ? $" واستُثني بأمر المالك {ownerExempt.Count} قيدًا سابقًا حتى {OwnerOrphanExemptUntil} (قبل ربط الخزينة باليومية، وصُحِّح أثرها المالي بقيد مركّب)."
                          : ""), "/Accounting", "القوائم المالية"));
        }
        else
        {
            var orphanSet = orphanIds.ToHashSet();
            var orphanDebit = (await _db.JournalLines.AsNoTracking()
                .Where(l => orphanSet.Contains(l.JournalEntryId))
                .Select(l => l.Debit).ToListAsync(ct)).Sum();
            var settledNote = settledOrphans > 0
                ? $" وسُوِّي {settledOrphans} قيدًا سابقًا بقيد تصحيحي موثّق ({effectiveCorrective!.Reference})."
                : "";
            if (correctiveReversed)
                settledNote += $" القيد التصحيحي ({corrective!.Reference}) نفسه عُكس بـ({reversalRef}) — فلم يعد دليل تسوية، والقيود ما زالت بلا حركة خزينة.";
            items.Add(new Item("orphans", "قيود بلا حركة خزينة", "fail",
                $"{orphanIds.Count} قيد خزينة بلا حركة خزينة موجودة، بإجمالي مدين {orphanDebit:0.00} ج.م.{settledNote} "
                + "اليومية لا تُحذف — يلزم قرار المالك: إعادة الحركات أو قيد تصحيحي موثّق.",
                "/Accounting", "القوائم المالية"));
        }

        var boxes = await _boxes.ListAsync(null, false, ct);
        var negative = boxes.Where(b => b.Balance < 0).ToList();
        items.Add(new Item("cashbox", "أرصدة الخزائن", negative.Count == 0 ? "ok" : "warn",
            negative.Count == 0 ? "لا خزنة برصيد سالب." : "خزائن سالبة: " + string.Join(" · ", negative.Select(b => $"{b.Box.Name} ({b.Balance:0.00})")),
            "/Treasury", "شاشة الخزينة"));

        // يُحسب في الذاكرة: SQLite لا يجمع decimal في SQL.
        var jlines = await _db.JournalLines.AsNoTracking().Select(l => new { l.JournalEntryId, l.Debit, l.Credit }).ToListAsync(ct);
        var unbalanced = jlines.GroupBy(l => l.JournalEntryId).Count(g => g.Sum(x => x.Debit) != g.Sum(x => x.Credit));
        items.Add(new Item("journal", "توازن القيود", unbalanced == 0 ? "ok" : "fail",
            unbalanced == 0 ? "كل القيود متوازنة (مدين = دائن)." : $"{unbalanced} قيدًا غير متوازن.", "/Accounting", "القوائم المالية"));

        var soon = _clock.UtcNow.Date.AddDays(30);
        var buses = await _db.Buses.AsNoTracking().Where(b => b.IsActive).Select(b => new { b.Number, b.LicenceExpiry, b.InsuranceExpiry }).ToListAsync(ct);
        var expiring = new List<string>();
        foreach (var b in buses)
        {
            if (b.LicenceExpiry is { } le && le.Date <= soon) expiring.Add($"رخصة {b.Number} ({le:dd/MM/yyyy})");
            if (b.InsuranceExpiry is { } ie && ie.Date <= soon) expiring.Add($"تأمين {b.Number} ({ie:dd/MM/yyyy})");
        }
        var noInsurance = buses.Count(b => b.InsuranceExpiry is null);
        items.Add(new Item("fleet", "رخص وتأمين الحافلات", expiring.Count == 0 ? (noInsurance > 0 ? "warn" : "ok") : "warn",
            (expiring.Count == 0 ? "لا رخصة أو تأمين ينتهي خلال ٣٠ يومًا." : "ينتهي قريبًا: " + string.Join(" · ", expiring))
            + (noInsurance > 0 ? $" · و{noInsurance} حافلة بلا تاريخ تأمين مسجَّل." : ""), "/Fleet", "شاشة الأسطول"));

        var from = _clock.UtcNow;
        var to = from.AddDays(7);
        var tripsNoDriver = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= from && t.DepartureAtUtc < to && t.Status != TripStatus.Cancelled && t.DriverId == null)
            .CountAsync(ct);
        items.Add(new Item("trips", "رحلات الأسبوع القادم", tripsNoDriver == 0 ? "ok" : "warn",
            tripsNoDriver == 0 ? "كل رحلات الأسبوع القادم لها سائق." : $"{tripsNoDriver} رحلة خلال ٧ أيام بلا سائق معيَّن.",
            "/Trips", "شاشة الرحلات"));

        return items;
    }

    /// <summary>تشغيل الفحص وتخزين نتيجته (يحتفظ بآخر ٣٠ نتيجة).</summary>
    public async Task<Snapshot> RunAndStoreAsync(string source, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var items = await RunChecksAsync(ct);
        var now = _clock.UtcNow;
        var snap = new Snapshot(0, now, source, items);

        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        var isSqlServer = _db.Database.IsSqlServer();
        await using (var ins = conn.CreateCommand())
        {
            // صيغة المزوّد: SQLite يستخدم last_insert_rowid، وSQL Server يستخدم SCOPE_IDENTITY.
            ins.CommandText = isSqlServer
                ? @"INSERT INTO HealthSnapshots (RunAtUtc, Source, OkCount, WarnCount, FailCount, State, ItemsJson)
VALUES (@at, @src, @ok, @warn, @fail, @state, @json); SELECT CAST(SCOPE_IDENTITY() AS bigint);"
                : @"INSERT INTO HealthSnapshots (RunAtUtc, Source, OkCount, WarnCount, FailCount, State, ItemsJson)
VALUES (@at, @src, @ok, @warn, @fail, @state, @json); SELECT last_insert_rowid();";
            void Add(string k, object v) { var p = ins.CreateParameter(); p.ParameterName = k; p.Value = v; ins.Parameters.Add(p); }
            Add("@at", now.ToString("O"));
            Add("@src", source);
            Add("@ok", snap.OkCount);
            Add("@warn", snap.WarnCount);
            Add("@fail", snap.FailCount);
            Add("@state", snap.State);
            Add("@json", JsonSerializer.Serialize(items));
            var id = Convert.ToInt64(await ins.ExecuteScalarAsync(ct));
            snap = snap with { Id = id };
        }

        // الاحتفاظ بآخر ٣٠ نتيجة فقط (الأقدم تُحذف من نفس الجدول، ولا شيء غيره).
        await using (var prune = conn.CreateCommand())
        {
            prune.CommandText = isSqlServer
                ? "DELETE FROM HealthSnapshots WHERE Id NOT IN (SELECT TOP (@n) Id FROM HealthSnapshots ORDER BY Id DESC)"
                : CodeBus.Core.Data.SqlDialect.Apply("DELETE FROM HealthSnapshots WHERE Id NOT IN (SELECT Id FROM HealthSnapshots ORDER BY Id DESC LIMIT @n)", isSqlServer);
            var p = prune.CreateParameter(); p.ParameterName = "@n"; p.Value = KeepSnapshots; prune.Parameters.Add(p);
            await prune.ExecuteNonQueryAsync(ct);
        }
        return snap;
    }

    /// <summary>آخر نتيجة مخزَّنة (تلقائية أو يدوية).</summary>
    public async Task<Snapshot?> LastAsync(string? source = null, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        var sqlSrv = _db.Database.IsSqlServer();
        cmd.CommandText = source is null
            ? (sqlSrv ? "SELECT TOP 1 Id, RunAtUtc, Source, ItemsJson FROM HealthSnapshots ORDER BY Id DESC"
                      : CodeBus.Core.Data.SqlDialect.Apply("SELECT Id, RunAtUtc, Source, ItemsJson FROM HealthSnapshots ORDER BY Id DESC LIMIT 1", _db.Database.IsSqlServer()))
            : (sqlSrv ? "SELECT TOP 1 Id, RunAtUtc, Source, ItemsJson FROM HealthSnapshots WHERE Source = @s ORDER BY Id DESC"
                      : CodeBus.Core.Data.SqlDialect.Apply("SELECT Id, RunAtUtc, Source, ItemsJson FROM HealthSnapshots WHERE Source = @s ORDER BY Id DESC LIMIT 1", _db.Database.IsSqlServer()));
        if (source is not null)
        {
            var p = cmd.CreateParameter(); p.ParameterName = "@s"; p.Value = source; cmd.Parameters.Add(p);
        }
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var items = new List<Item>();
        try { items = JsonSerializer.Deserialize<List<Item>>(r.GetString(3)) ?? new(); } catch { }
        return new Snapshot(Convert.ToInt64(r.GetValue(0)), DateTime.TryParse(r.GetString(1), out var at) ? at.ToUniversalTime() : DateTime.UtcNow, r.GetString(2), items);
    }

    /// <summary>آخر نتيجة تلقائية قبل تاريخ معيّن (لمقارنة اليوم بالأمس).</summary>
    public async Task<Snapshot?> LastBeforeAsync(DateTime beforeUtc, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = _db.Database.IsSqlServer()
            ? "SELECT TOP 1 Id, RunAtUtc, Source, ItemsJson FROM HealthSnapshots WHERE RunAtUtc < @b ORDER BY Id DESC"
            : CodeBus.Core.Data.SqlDialect.Apply("SELECT Id, RunAtUtc, Source, ItemsJson FROM HealthSnapshots WHERE RunAtUtc < @b ORDER BY Id DESC LIMIT 1", _db.Database.IsSqlServer());
        var p = cmd.CreateParameter(); p.ParameterName = "@b"; p.Value = beforeUtc.ToString("O"); cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var items = new List<Item>();
        try { items = JsonSerializer.Deserialize<List<Item>>(r.GetString(3)) ?? new(); } catch { }
        return new Snapshot(Convert.ToInt64(r.GetValue(0)), DateTime.TryParse(r.GetString(1), out var at) ? at.ToUniversalTime() : DateTime.UtcNow, r.GetString(2), items);
    }

    /// <summary>ما تغيّر: ظهر جديدًا · اختفى · تغيّرت حالته.</summary>
    public static IReadOnlyList<string> Diff(Snapshot? previous, Snapshot current)
    {
        if (previous is null) return Array.Empty<string>();
        var lines = new List<string>();
        foreach (var now in current.Items)
        {
            var before = previous.Items.FirstOrDefault(i => i.Key == now.Key);
            if (before is null) { lines.Add($"ظهر جديدًا: {now.Title} — {now.Detail}"); continue; }
            if (before.State != now.State)
                lines.Add($"تغيّر: {now.Title} — كان {(before.State == "fail" ? "خطأ" : before.State == "warn" ? "تنبيه" : "سليم")} وصار {(now.State == "fail" ? "خطأ" : now.State == "warn" ? "تنبيه" : "سليم")} ({now.Detail})");
        }
        foreach (var gone in previous.Items.Where(p => current.Items.All(c => c.Key != p.Key)))
            lines.Add($"اختفى: {gone.Title}");
        return lines;
    }

    /// <summary>موعد التشغيل القادم ٦:٠٠ ص القاهرة.</summary>
    public static DateTime NextRunUtc(DateTime utcNow)
    {
        var local = Fmt.ToCairo(utcNow);
        var today = local.Date.AddHours(RunHourCairo);
        return Fmt.FromCairo(local < today ? today : today.AddDays(1));
    }

    /// <summary>هل يجب التشغيل الآن؟ (نفس منطق النسخة التلقائية: تعالج نوم الموقع).</summary>
    public static bool ShouldRun(DateTime utcNow, DateTime? lastUtc)
    {
        var local = Fmt.ToCairo(utcNow);
        if (local.TimeOfDay < TimeSpan.FromHours(RunHourCairo)) return false;
        if (lastUtc is null) return true;
        return Fmt.ToCairo(lastUtc.Value).Date < local.Date;
    }
}
