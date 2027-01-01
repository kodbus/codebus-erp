using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// وضع القراءة فقط التلقائي للمكتب (البند ٣، أمر المالك ٣١ ديسمبر):
/// بعد يوم مكتمل، إذا اتفق حسابان مستقلان على فرق غير صفري — الخزنة مقابل حركة الوردية،
/// والخزنة مقابل حركة القيود النقدية — وتكرّر نفس الفرق في فحص سابق متباعد، يُغلق البيع على هذا المكتب تلقائيًا.
/// القراءة والطباعة تعملان كما هما؛ يُغلق البيع وحده. الفتح بيد المالك وبسبب مكتوب، وكل إغلاق وفتح مسجَّل.
/// </summary>
public sealed class ReadOnlyModeService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly AlertService _alerts;
    private readonly ShiftService _shifts;
    private readonly SettingsService _settings;

    /// <summary>أقل مدة بين فحصين ليُعدّ الفرق ثابتًا لا عابرًا (٣٠ دقيقة).</summary>
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromMinutes(30);

    public ReadOnlyModeService(CodeBusDbContext db, IAppClock clock, AuditService audit, AlertService alerts, ShiftService shifts,
        SettingsService settings)
    {
        _settings = settings;
        _db = db;
        _clock = clock;
        _audit = audit;
        _alerts = alerts;
        _shifts = shifts;
    }

    /// <summary>ثلاثة أرقام ليوم واحد في مكتب واحد: الخزنة، وحركة الوردية، وحركة القيود النقدية.</summary>
    public sealed record Flows(decimal TreasuryNet, decimal ShiftFlow, int ShiftCount, decimal JournalCashNet, int JournalLineCount)
    {
        /// <summary>الخزنة مقابل ما عدّه الموظف في الوردية.</summary>
        public decimal DiffShift => decimal.Round(TreasuryNet - ShiftFlow, 2);
        /// <summary>القيود النقدية مقابل ما عدّه الموظف في الوردية.</summary>
        public decimal DiffJournal => decimal.Round(JournalCashNet - ShiftFlow, 2);
    }

    /// <summary>نتيجة فحص مكتب واحد في يوم واحد.</summary>
    public sealed record Evaluation(
        int OfficeId, string OfficeName, string Day, Flows Numbers,
        bool Agreed, bool Persistent, bool Activated, string Note);

    public Task<List<OfficeReadOnly>> ActiveAsync(CancellationToken ct = default) =>
        _db.OfficeReadOnlys.AsNoTracking().Where(r => r.ReleasedAtUtc == null)
            .OrderBy(r => r.OfficeName).ToListAsync(ct);

    public Task<OfficeReadOnly?> ActiveForOfficeAsync(int officeId, CancellationToken ct = default) =>
        _db.OfficeReadOnlys.AsNoTracking()
            .Where(r => r.OfficeId == officeId && r.ReleasedAtUtc == null)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);

    /// <summary>هل البيع مغلق على هذا المكتب الآن؟ (يُستدعى في مسار البيع نفسه).</summary>
    public async Task<OfficeReadOnly?> SellingBlockedAsync(int officeId, CancellationToken ct = default)
        => officeId <= 0 ? null : await ActiveForOfficeAsync(officeId, ct);

    public Task<List<OfficeReadOnly>> RecentAsync(int take = 60, CancellationToken ct = default) =>
        _db.OfficeReadOnlys.AsNoTracking().OrderByDescending(r => r.Id).Take(take).ToListAsync(ct);

    /// <summary>حساب الأرقام الثلاثة لمكتب واحد في يوم واحد (بتوقيت القاهرة).</summary>
    public async Task<Flows> FlowsAsync(int officeId, DateTime cairoDay, CancellationToken ct = default)
    {
        var fromUtc = Fmt.FromCairo(cairoDay.Date);
        var toUtc = Fmt.FromCairo(cairoDay.Date.AddDays(1));
        var day = cairoDay.Date.ToString("yyyy-MM-dd");

        // الخزنة: مجموع الداخل ناقص الخارج من حركات اليوم.
        var cash = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.OfficeId == officeId && t.OccurredAtUtc >= fromUtc && t.OccurredAtUtc < toUtc)
            .Select(t => new { t.Direction, t.Amount }).ToListAsync(ct);
        var treasuryNet = decimal.Round(
            cash.Where(c => c.Direction == LedgerDirection.In).Sum(c => c.Amount)
            - cash.Where(c => c.Direction == LedgerDirection.Out).Sum(c => c.Amount), 2);

        // الوردية: حركة الورديات المقفلة في هذا اليوم = المسلَّم ناقص الفكة.
        var (shiftFlow, shiftCount) = await ShiftFlowAsync(officeId, fromUtc, toUtc, ct);

        // القيود النقدية: سطور حسابات الخزائن (1010-xx) والمحفظة (1011) لهذا اليوم.
        var lines = await (from l in _db.JournalLines.AsNoTracking()
                           join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.Id
                           where e.EntryDate == day
                                 && (e.OfficeId == null || e.OfficeId == officeId)
                                 && (l.AccountCode.StartsWith("1010") || l.AccountCode.StartsWith("1011"))
                           select new { l.Debit, l.Credit }).ToListAsync(ct);
        var journalCashNet = decimal.Round(lines.Sum(l => l.Debit) - lines.Sum(l => l.Credit), 2);

        return new Flows(treasuryNet, shiftFlow, shiftCount, journalCashNet, lines.Count);
    }

    /// <summary>الحد الأدنى لفرق يُغلق البيع — من الإعدادات، والافتراضي ٥ ج.م.</summary>
    public async Task<decimal> MinDiffAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(SettingsService.ReadOnlyMinDiff,
            SettingsService.DefaultReadOnlyMinDiff.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        return decimal.TryParse(raw, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0
            ? v : SettingsService.DefaultReadOnlyMinDiff;
    }

    /// <summary>هل هناك وردية مفتوحة على المكتب الآن؟ (لا تُغلق الوردية، يُسجَّل الإشعار فقط).</summary>
    private async Task<bool> HasOpenShiftAsync(int officeId, CancellationToken ct)
    {
        try
        {
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = Data.SqlDialect.Apply(
                "SELECT COUNT(*) FROM Shifts WHERE OfficeId = @o AND IsOpen = 1", _db.Database.IsSqlServer());
            var po = cmd.CreateParameter(); po.ParameterName = "@o"; po.Value = officeId; cmd.Parameters.Add(po);
            var value = await cmd.ExecuteScalarAsync(ct);
            return value is not null && Convert.ToInt32(value) > 0;
        }
        catch { return false; }
    }

    private async Task<(decimal Flow, int Count)> ShiftFlowAsync(int officeId, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var flow = 0m;
        var count = 0;
        try
        {
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = Data.SqlDialect.Apply(
                "SELECT OpeningFloat, DeclaredCash FROM Shifts WHERE OfficeId = @o AND IsOpen = 0 AND ClosedAtUtc >= @f AND ClosedAtUtc < @t",
                _db.Database.IsSqlServer());
            var po = cmd.CreateParameter(); po.ParameterName = "@o"; po.Value = officeId; cmd.Parameters.Add(po);
            var pf = cmd.CreateParameter(); pf.ParameterName = "@f"; pf.Value = fromUtc; cmd.Parameters.Add(pf);
            var pt = cmd.CreateParameter(); pt.ParameterName = "@t"; pt.Value = toUtc; cmd.Parameters.Add(pt);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var open = ParseMoney(r.IsDBNull(0) ? null : r.GetValue(0));
                var declared = ParseMoney(r.IsDBNull(1) ? null : r.GetValue(1));
                flow += declared - open;
                count++;
            }
        }
        catch { /* لا ورديات بعد */ }
        return (decimal.Round(flow, 2), count);
    }

    private static decimal ParseMoney(object? value)
    {
        if (value is null) return 0m;
        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "0";
        return decimal.TryParse(text, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }

    /// <summary>
    /// فحص يوم مكتمل لكل المكاتب: يحسب الأرقام الثلاثة، يسجّل الفحص، ويغلق البيع عند تحقّق الشرطين.
    /// لا يكتب شيئًا على مكتب سليم، ولا يمسّ مكتبًا مغلقًا بالفعل.
    /// </summary>
    public async Task<IReadOnlyList<Evaluation>> EvaluateDayAsync(DateTime cairoDay, CancellationToken ct = default)
    {
        var day = cairoDay.Date;
        var key = day.ToString("yyyy-MM-dd");
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct))
            .Select(o => new { o.Id, o.Name }).ToList();
        var active = await ActiveAsync(ct);
        var activeOffices = active.Select(a => a.OfficeId).ToHashSet();
        var results = new List<Evaluation>();

        foreach (var office in offices)
        {
            var n = await FlowsAsync(office.Id, day, ct);
            // مكتب بلا حركة إطلاقًا: لا فرق ولا إغلاق (شاشة فارغة ليست عطلًا).
            if (n.TreasuryNet == 0 && n.ShiftCount == 0 && n.JournalLineCount == 0)
            {
                results.Add(new Evaluation(office.Id, office.Name, key, n, false, false, false, "لا حركة في هذا اليوم."));
                continue;
            }

            // الحد الأدنى (قرار main ٣١ ديسمبر): البرنامج لا يوقف البيع على فرق قرش.
            var minDiff = await MinDiffAsync(ct);
            // حسابان مستقلان: الخزنة مقابل حركة الوردية، والخزنة مقابل حركة القيود النقدية.
            // لا يُعدّ الفرق مؤكَّدًا إلا إذا قال الحسابان نفس الرقم، وكل حساب فيه بيانات.
            var agreed = Math.Abs(n.DiffShift) >= Math.Max(0.01m, minDiff)
                         && Math.Abs(n.DiffShift - n.DiffJournal) < 0.01m
                         && n.ShiftCount > 0
                         && n.JournalLineCount > 0;

            var now = _clock.UtcNow;
            var prior = await _db.OfficeReadOnlyChecks.AsNoTracking()
                .Where(c => c.OfficeId == office.Id && c.Day == key && c.Agreed
                            && c.CheckedAtUtc <= now - ConfirmWindow)
                .OrderByDescending(c => c.CheckedAtUtc).FirstOrDefaultAsync(ct);
            var persistent = agreed && prior is not null && Math.Abs(prior.DiffFirst - n.DiffShift) < 0.01m;

            _db.OfficeReadOnlyChecks.Add(new OfficeReadOnlyCheck
            {
                OfficeId = office.Id,
                Day = key,
                DiffFirst = n.DiffShift,
                DiffSecond = n.DiffJournal,
                Agreed = agreed,
                CheckedAtUtc = now
            });

            var note = !agreed
                ? (Math.Abs(n.DiffShift) < 0.01m
                    ? "لا فرق."
                    : Math.Abs(n.DiffShift) < minDiff
                        ? $"فرق صغير تحت الحد ({Fmt.Money(n.DiffShift)} أقل من {Fmt.Money(minDiff)}) — لم يُغلق شيء."
                        : $"فرق غير مؤكَّد: الخزنة−الوردية {Fmt.Money(n.DiffShift)} والقيود−الوردية {Fmt.Money(n.DiffJournal)}.")
                : (persistent ? "فرق مؤكَّد وثابت." : "فرق مؤكَّد في أول فحص — ينتظر فحصًا ثانيًا بعد ٣٠ دقيقة.");

            if (agreed && persistent && !activeOffices.Contains(office.Id))
            {
                var shiftOpen = await HasOpenShiftAsync(office.Id, ct);
                var reason = $"فرق مؤكَّد في يوم {key}: الخزنة {Fmt.Money(n.TreasuryNet)}، " +
                             $"القيود النقدية {Fmt.Money(n.JournalCashNet)}، وما عدّه الموظف في الوردية {Fmt.Money(n.ShiftFlow)} " +
                             $"→ فرق {Fmt.Money(n.DiffShift)} قال به حسابان مستقلان.";
                _db.OfficeReadOnlys.Add(new OfficeReadOnly
                {
                    OfficeId = office.Id,
                    OfficeName = office.Name,
                    Day = key,
                    DiffAmount = n.DiffShift,
                    Reason = reason,
                    Source = "auto",
                    ActivatedAtUtc = now,
                    ActivatedByName = "الفحص التلقائي",
                    ShiftOpenAtActivation = shiftOpen
                });
                activeOffices.Add(office.Id);
                // كل إغلاق مسجَّل: بمن ومتى ولأي فرق.
                _audit.Log(null, "وضع قراءة فقط", "Office", office.Id.ToString(),
                    $"إغلاق تلقائي للبيع — {reason}");
                await _db.SaveChangesAsync(ct);
                await _alerts.RaiseAsync("readonly",
                    $"قراءة فقط على مكتب {office.Name} — البيع مغلق",
                    reason + (shiftOpen
                        ? " والوردية مفتوحة الآن: لم تُغلق الوردية، أُغلق البيع فقط."
                        : string.Empty)
                    + " الإلغاء ورد المبلغ يعملان، والقراءة والطباعة تعملان."
                    + $" للفتح: شاشة المكاتب ← زر «🔓 فتح البيع» على مكتب {office.Name} (للمالك وحده، بسبب مكتوب).",
                    null, "Office", office.Id.ToString(), ct);
                results.Add(new Evaluation(office.Id, office.Name, key, n, true, true, true,
                    "أُغلق البيع على هذا المكتب تلقائيًا."));
                continue;
            }

            if (agreed && persistent) note = "الفرق مؤكَّد، والمكتب مغلق بالفعل.";
            results.Add(new Evaluation(office.Id, office.Name, key, n, agreed, persistent, false, note));
            await _db.SaveChangesAsync(ct);
        }

        await _db.SaveChangesAsync(ct);
        return results;
    }

    /// <summary>فتح البيع على مكتب: للمالك وحده، بسبب مكتوب، وكل فتح مسجَّل.</summary>
    public async Task<OperationResult<OfficeReadOnly>> ReleaseAsync(Actor actor, int officeId, string? reason,
        CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<OfficeReadOnly>.Fail("فتح البيع على مكتب في وضع القراءة للمالك وحده.", "forbidden");
        var text = (reason ?? string.Empty).Trim();
        if (text.Length < 5)
            return OperationResult<OfficeReadOnly>.Fail("سبب الفتح مكتوب ومطلوب (٥ أحرف على الأقل).", "reason_required");
        if (text.Length > 300) text = text[..300];

        var row = await _db.OfficeReadOnlys
            .Where(r => r.OfficeId == officeId && r.ReleasedAtUtc == null)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (row is null)
            return OperationResult<OfficeReadOnly>.Fail("هذا المكتب ليس في وضع قراءة فقط.", "not_locked");

        row.ReleasedAtUtc = _clock.UtcNow;
        row.ReleasedByUserId = actor.UserId;
        row.ReleasedByName = actor.UserName;
        row.ReleaseReason = text;
        _audit.Log(actor, "وضع قراءة فقط", "Office", officeId.ToString(),
            $"فتح البيع يدويًا على مكتب {row.OfficeName} — السبب: {text}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<OfficeReadOnly>.Ok(row);
    }
}
