using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// أمر المالك ١ يناير ٢٠٢٧: «زر تصفير الحركات» — في مرحلة التجربة، يمحو الحركات فقط
/// (تذاكر، مدفوعات، خزينة، قيود، تحصيلات، روابط دفع، وطلبات مرتبطة) ويُبقي الأساسيات
/// (مكاتب، مستخدمين، حافلات، سائقين، خطوط، محطات، عملاء، أصناف، إعدادات، بيانات دفع، صلاحيات).
/// لا يمسح سجل التدقيق أبدًا — بل يكتب فيه سطرًا بالنسخة الاحتياطية والأعداد.
/// </summary>
public sealed class DataResetService
{
    private readonly CodeBusDbContext _db;
    private readonly BackupService _backup;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public DataResetService(CodeBusDbContext db, BackupService backup, AuditService audit, IAppClock clock)
    {
        _db = db; _backup = backup; _audit = audit; _clock = clock;
    }

    /// <summary>الجدول الذي تُحذف صفوفه، بترتيب آمن (الأبناء قبل الآباء).</summary>
    public static readonly (string Table, string Label)[] Order =
    {
        ("PaymentLinks", "روابط الدفع"),
        ("SeatDelegations", "تفويضات المقاعد"),
        ("SeatRequests", "طلبات مقاعد"),
        ("SeatWaitlists", "قوائم الانتظار"),
        ("SeatAllocations", "تخصيصات المقاعد"),
        ("BookingDrafts", "مسودات الحجز"),
        ("OnlineBookings", "الحجوزات الإلكترونية"),
        ("ShipmentStatusLogs", "سجل حالات الشحن"),
        ("Shipments", "الشحنات"),
        ("SalesInvoiceLines", "بنود الفواتير"),
        ("SalesInvoices", "الفواتير"),
        ("CreditNotes", "إشعارات الدائن"),
        ("QuoteLines", "بنود عروض الأسعار"),
        ("Quotes", "عروض الأسعار"),
        ("JournalLines", "بنود القيود"),
        ("JournalEntries", "القيود المحاسبية"),
        ("TreasuryTransactions", "حركات الخزينة"),
        ("EmployeeCollections", "تحصيلات الموظفين"),
        ("EmployeeRemittances", "توريدات الموظفين"),
        ("Expenses", "المصروفات"),
        ("CancellationRequests", "طلبات الإلغاء"),
        ("ApprovalSteps", "خطوات الموافقة"),
        ("ApprovalRequests", "طلبات الموافقة"),
        ("LoyaltyPoints", "نقاط الركاب"),
        ("WalletTransactions", "حركات محافظ الركاب"),
        ("AgentWalletEntries", "حركات محافظ المكاتب"),
        ("TripReviews", "مراجعات الرحلات"),
        ("TripComments", "تعليقات الرحلات"),
        ("TripNotices", "إشعارات الرحلات"),
        ("Tickets", "التذاكر")
    };

    /// <summary>جداول لا يلمسها التصفير أبدًا — تُعرض للمالك في المعاينة كسطر «سيُبقى».</summary>
    public static readonly string[] Kept =
    {
        "المكاتب والفروع", "المستخدمون وكلمات السر", "الصلاحيات", "الإعدادات",
        "الحافلات والسائقون والمشرفون", "الخطوط والمحطات", "العملاء وقوائم الأسعار",
        "الأصناف والمخازن", "بيانات الدفع للمكاتب", "سجل التدقيق (لا يُمسح)",
        "تتبع GPS: أجهزة الحافلات ومواقعها (TrackingDevices / TrackingPositions)",
        "بتروآب: الإعدادات وبيانات الربط والحالة (PetroAppState / PetroAppBalance)"
    };

    public static readonly (string Table, string Label)[] TripTables =
    {
        ("Trips", "الرحلات")
    };

    private async Task<long> CountAsync(string table, CancellationToken ct)
    {
        try
        {
            await using var cmd = _db.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM [{table}]";
            if (_db.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
                await _db.Database.OpenConnectionAsync(ct);
            var v = await cmd.ExecuteScalarAsync(ct);
            return Convert.ToInt64(v ?? 0);
        }
        catch { return -1; }
    }

    /// <summary>معاينة: أعداد ما سيُحذف بلا حذف أي شيء.</summary>
    public async Task<List<(string Label, long Count)>> PreviewAsync(bool includeTrips, CancellationToken ct = default)
    {
        var list = new List<(string, long)>();
        foreach (var (t, label) in Order)
        {
            var n = await CountAsync(t, ct);
            if (n != 0) list.Add((label, n));
        }
        if (includeTrips)
        {
            var n = await CountAsync("Trips", ct);
            if (n != 0) list.Add(("الرحلات", n));
        }
        return list;
    }

    /// <summary>التنفيذ: نسخة احتياطية أولًا، ثم الحذف في معاملة واحدة، ثم سطر تدقيق.</summary>
    public async Task<OperationResult<string>> ExecuteAsync(Actor actor, string? word, bool includeTrips, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<string>.Fail("تصفير الحركات للمالك وحده.", "forbidden");
        if ((word ?? "").Trim() != "تصفير")
            return OperationResult<string>.Fail("اكتب كلمة «تصفير» في الخانة ثم اضغط التنفيذ.", "confirm_required");

        var backup = await _backup.CreateAsync(actor, "نسخة تلقائية قبل تصفير الحركات", ct);
        if (!backup.Succeeded || backup.Value is null)
            return OperationResult<string>.Fail("تعذّر أخذ النسخة الاحتياطية — أُوقف التصفير: " + backup.Error, "backup_failed");

        var deleted = new List<string>();
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var tables = includeTrips ? Order.Concat(TripTables).ToArray() : Order;
            foreach (var (t, label) in tables)
            {
                // العدد يُقرأ قبل الحذف: ExecuteSqlRawAsync لا يرجع عدد الصفوف المحذوفة بثقة في هذا المزوّد،
                // وكان ذلك يُظهر «لا حركات لحذفها» في سطر التدقيق رغم حذف البيانات فعلًا (عيب ١ يناير).
                long before;
                try { before = await CountAsync(t, ct); } catch { continue; }
                if (before < 0) continue;      // جدول غير موجود
                if (before == 0) { continue; }
                try { await _db.Database.ExecuteSqlRawAsync($"DELETE FROM [{t}]", ct); }
                catch { continue; }            // مقيّد بمفتاح أجنبي — يُترك للأب
                var after = await CountAsync(t, ct);
                var n = before - (after < 0 ? 0 : after);
                deleted.Add($"{label} {n}");
            }
            await tx.CommitAsync(ct);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            return OperationResult<string>.Fail("فشل التصفير وأُعيد كل شيء كما كان: " + ex.Message, "reset_failed");
        }

        var summary = deleted.Count == 0 ? "لا حركات لحذفها" : string.Join(" · ", deleted);
        _audit.Log(actor, "تصفير الحركات", "System", "reset",
            $"تصفير الحركات — {actor.UserName} — {Fmt.DateTime12(_clock.UtcNow)} — نسخة احتياطية: {backup.Value.Name} — المحذوف: {summary}"
            + (includeTrips ? " — مع الرحلات" : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok($"{backup.Value.Name}|{summary}");
    }
}

/// <summary>
/// أمر المالك ١:٥٤ — حذف نهائي لرحلة فحص واحدة بكل ما تعلّق بها (تذاكر، حركات خزينة وعكوسها،
/// قيود اليومية المرتبطة بها، تخصيصات المقاعد، روابط الدفع). للمالك وحده، بعد نسخة احتياطية،
/// وبسطر تدقيق يوثّق الأعداد. هذا استثناء صريح من قاعدة «لا حذف للقيود» لهذه الحالة وحدها.
/// </summary>
public sealed class TripPurgeService
{
    private readonly CodeBusDbContext _db;
    private readonly BackupService _backup;
    private readonly AuditService _audit;

    public TripPurgeService(CodeBusDbContext db, BackupService backup, AuditService audit)
    { _db = db; _backup = backup; _audit = audit; }

    public async Task<OperationResult<string>> PurgeAsync(Actor actor, int tripId, string? reason, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult<string>.Fail("حذف رحلة نهائيًا للمالك وحده.", "forbidden");
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<string>.Fail("الرحلة غير موجودة.", "not_found");

        var backup = await _backup.CreateAsync(actor, "نسخة تلقائية قبل حذف رحلة فحص", ct);
        if (!backup.Succeeded || backup.Value is null)
            return OperationResult<string>.Fail("تعذّر أخذ النسخة الاحتياطية — أُوقف الحذف: " + backup.Error, "backup_failed");

        var counts = new List<string>();
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            async Task<int> Run(string sql)
            {
                try { return await _db.Database.ExecuteSqlRawAsync(sql, ct); } catch { return -1; }
            }
            var p = tripId;
            var t = await Run($"DELETE FROM [PaymentLinks] WHERE [TicketId] IN (SELECT [Id] FROM [Tickets] WHERE [TripId] = {p})");
            if (t > 0) counts.Add($"روابط {t}");
            var t2 = await Run($"DELETE FROM [SeatAllocations] WHERE [TicketId] IN (SELECT [Id] FROM [Tickets] WHERE [TripId] = {p})");
            if (t2 > 0) counts.Add($"تخصيصات {t2}");
            var t3 = await Run($"DELETE FROM [SeatWaitlists] WHERE [TripId] = {p}");
            if (t3 > 0) counts.Add($"انتظار {t3}");

            // إصلاح عيب ١ يناير (٤ قيود يتيمة 920–923): كان العكس يُحذف أولًا، ثم تُحذف القيود
            // بالبحث في الحركات الباقية — فتبقى قيود العكس بلا حركة. الآن: تُجمع كل حركات الرحلة
            // (بما فيها العكسية)، تُحذف قيودها وبنودها أولًا، ثم تُحذف الحركات نفسها.
            var moveIds = await _db.TreasuryTransactions.AsNoTracking()
                .Where(x => x.TripId == p).Select(x => x.Id).ToListAsync(ct);
            if (moveIds.Count > 0)
            {
                var idSet = moveIds.Select(x => x.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var linkedEntries = await _db.JournalEntries.Include(e => e.Lines)
                    .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null && idSet.Contains(e.SourceId))
                    .ToListAsync(ct);
                if (linkedEntries.Count > 0)
                {
                    _db.AllowHardDelete = true;   // مسار مأمور من المالك: حذف رحلة فحص
                    _db.JournalLines.RemoveRange(linkedEntries.SelectMany(e => e.Lines));
                    _db.JournalEntries.RemoveRange(linkedEntries);
                    counts.Add($"قيود {linkedEntries.Count}");
                }
                var tripMoves = await _db.TreasuryTransactions.Where(x => x.TripId == p).ToListAsync(ct);
                _db.AllowHardDelete = true;
                _db.TreasuryTransactions.RemoveRange(tripMoves);
                counts.Add($"حركات خزينة {tripMoves.Count}");
                await _db.SaveChangesAsync(ct);
            }
            var t8 = await Run($"DELETE FROM [Tickets] WHERE [TripId] = {p}");
            if (t8 > 0) counts.Add($"تذاكر {t8}");
            var t9 = await Run($"DELETE FROM [Trips] WHERE [Id] = {p}");
            if (t9 > 0) counts.Add($"رحلة {t9}");
            await tx.CommitAsync(ct);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            return OperationResult<string>.Fail("فشل الحذف وأُعيد كل شيء: " + ex.Message, "purge_failed");
        }

        var summary = counts.Count == 0 ? "لا شيء" : string.Join(" · ", counts);
        _audit.Log(actor, "حذف رحلة فحص", "Trip", tripId.ToString(),
            $"حذف رحلة {trip.Code} — {trip.LineName} — بأمر المالك — المحذوف: {summary} — النسخة: {backup.Value.Name}"
            + (string.IsNullOrWhiteSpace(reason) ? "" : " — السبب: " + reason!.Trim()));
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok($"{backup.Value.Name}|{summary}");
    }

    /// <summary>
    /// أمر المالك ١:٠١ — حذف محطة أنشأها الفحص بكل خطوطها. للمالك وحده، بعد نسخة احتياطية، بسطر تدقيق.
    /// </summary>
    public async Task<OperationResult<string>> PurgeStationAsync(Actor actor, int stationId, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult<string>.Fail("حذف المحطات نهائيًا للمالك وحده.", "forbidden");
        var st = await _db.Stations.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stationId, ct);
        if (st is null) return OperationResult<string>.Fail("المحطة غير موجودة.", "not_found");
        var backup = await _backup.CreateAsync(actor, "نسخة تلقائية قبل حذف محطة فحص", ct);
        if (!backup.Succeeded || backup.Value is null)
            return OperationResult<string>.Fail("تعذّر أخذ النسخة الاحتياطية — أُوقف الحذف.", "backup_failed");
        var counts = new List<string>();
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            async Task Run(string sql)
            {
                try { var n = await _db.Database.ExecuteSqlRawAsync(sql, ct); if (n > 0) counts.Add($"{n}"); } catch { }
            }
            await Run($"DELETE FROM [Routes] WHERE [FromStationId] = {stationId} OR [ToStationId] = {stationId}");
            await Run($"DELETE FROM [Stations] WHERE [Id] = {stationId}");
            await tx.CommitAsync(ct);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            return OperationResult<string>.Fail("فشل الحذف وأُعيد كل شيء: " + ex.Message, "purge_failed");
        }
        _audit.Log(actor, "حذف محطة فحص", "Station", stationId.ToString(),
            $"حذف محطة «{st.Name}» بكل خطوطها — بأمر المالك — النسخة: {backup.Value.Name}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(backup.Value.Name);
    }
}
