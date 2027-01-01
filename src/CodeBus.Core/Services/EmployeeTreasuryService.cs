using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// خزينة الموظف (طلب المالك ٢٤ ديسمبر): لا رصيد مخزَّن — كل شيء يُحسب من صفوف حركات الخزينة.
/// الحائز = <see cref="TreasuryTransaction.EmployeeId"/> وإن كان فارغًا فـ UserId (توافق خلفي empId = by).
/// مستند «تسليم نقدية» يكتب صفّين بنفس transferId: خارج من الموظف وداخل إلى الفرع، فمجموع خزينة الفرع لا يتغيّر.
/// </summary>
public sealed class EmployeeTreasuryService
{
    public const string DeliveryCategory = "تسليم نقدية";

    /// <summary>تحويل عهدة بين موظفين في المكتب نفسه (طلب المالك ٢٤ ديسمبر) — لا يمسّ الخزينة ولا يُخرج مالًا من المكتب.</summary>
    public const string EmployeeTransferCategory = "تحويل بين الموظفين";

    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;
    private readonly UserNotificationService? _notifications;

    public EmployeeTreasuryService(CodeBusDbContext db, AuditService audit, IAppClock clock, UserNotificationService? notifications = null)
    {
        _db = db; _audit = audit; _clock = clock; _notifications = notifications;
    }

    public sealed record HolderRow(int HolderUserId, string Name, decimal In, decimal Out, decimal Holding, int Movements);
    public sealed record DayRow(DateTime OccurredAtUtc, string Direction, decimal Amount, string Category, string Description, string? TransferId, string? ProofPath = null, int TxId = 0);
    public sealed record MethodRow(string Method, decimal Amount, int Count);
    public sealed record EmployeeDay(
        int HolderUserId, string Name, string Date,
        decimal Opening, decimal In, decimal Out, decimal Closing,
        IReadOnlyList<DayRow> Movements, IReadOnlyList<MethodRow> Collections, IReadOnlyList<string> TransferProofs);

    /// <summary>
    /// الحائز الفعلي: empId إن وُجد وإلا by (UserId) — كما قرّر المالك.
    /// صفّ «داخل إلى الفرع» في مستند التسليم ليس بيد أحد، فلا يُحسب لحائز (0 = الخزينة).
    /// </summary>
    public static int HolderOf(TreasuryTransaction m)
        => m.Category == DeliveryCategory && m.Direction == LedgerDirection.In ? 0 : (m.EmployeeId ?? m.UserId);

    private async Task<Dictionary<int, string>> NamesAsync(CancellationToken ct)
    {
        var users = await _db.Users.AsNoTracking().Select(u => new { u.Id, u.FullName, u.UserName }).ToListAsync(ct);
        var employees = await _db.Employees.AsNoTracking().Where(e => e.UserId != null)
            .Select(e => new { e.UserId, e.FullName }).ToListAsync(ct);
        var map = new Dictionary<int, string>();
        foreach (var e in employees) map[e.UserId!.Value] = e.FullName;
        foreach (var u in users) if (!map.ContainsKey(u.Id)) map[u.Id] = u.FullName;
        return map;
    }

    /// <summary>«عند الموظفين» من التقسيم: مجموع الداخل ناقص الخارج لكل حائز — بلا أي معادلة بيع موازية.</summary>
    public async Task<IReadOnlyList<HolderRow>> HoldingsAsync(CancellationToken ct = default)
    {
        var rows = await _db.TreasuryTransactions.AsNoTracking().ToListAsync(ct);
        var names = await NamesAsync(ct);
        return rows
            .Where(m => HolderOf(m) != 0)
            .GroupBy(HolderOf)
            .Select(g =>
            {
                var inSum = g.Where(m => m.Direction == LedgerDirection.In).Sum(m => m.Amount);
                var outSum = g.Where(m => m.Direction == LedgerDirection.Out).Sum(m => m.Amount);
                return new HolderRow(g.Key, names.TryGetValue(g.Key, out var n) ? n : ("#" + g.Key),
                    decimal.Round(inSum, 2), decimal.Round(outSum, 2), decimal.Round(inSum - outSum, 2), g.Count());
            })
            .Where(r => r.Holding != 0m || r.Movements > 0)
            .OrderByDescending(r => r.Holding)
            .ToList();
    }

    /// <summary>يومية الموظف: رصيد أول اليوم، الداخل، الخارج، الرصيد الختامي، حركات اليوم، وتحصيلات اليوم حسب طريقة الدفع.</summary>
    public async Task<EmployeeDay> DayAsync(int holderUserId, string? date, CancellationToken ct = default)
    {
        var day = string.IsNullOrWhiteSpace(date) ? Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd") : date!;
        var rows = await _db.TreasuryTransactions.AsNoTracking().ToListAsync(ct);
        var mine = rows.Where(m => HolderOf(m) == holderUserId).ToList();
        var names = await NamesAsync(ct);

        var opening = mine.Where(m => Fmt.ToCairo(m.OccurredAtUtc).ToString("yyyy-MM-dd").CompareTo(day) < 0)
            .Sum(m => (m.Direction == LedgerDirection.In ? m.Amount : -m.Amount));
        var today = mine.Where(m => Fmt.ToCairo(m.OccurredAtUtc).ToString("yyyy-MM-dd") == day).OrderBy(m => m.OccurredAtUtc).ToList();
        var inSum = today.Where(m => m.Direction == LedgerDirection.In).Sum(m => m.Amount);
        var outSum = today.Where(m => m.Direction == LedgerDirection.Out).Sum(m => m.Amount);

        var methods = today.Where(m => m.Direction == LedgerDirection.In)
            .GroupBy(m => string.IsNullOrWhiteSpace(m.Method) ? "cash" : m.Method!)
            .Select(g => new MethodRow(MethodName(g.Key), decimal.Round(g.Sum(m => m.Amount), 2), g.Count()))
            .OrderByDescending(r => r.Amount).ToList();

        var proofs = today.Where(m => !string.IsNullOrWhiteSpace(m.TransferId)).Select(m => m.TransferId!).Distinct().ToList();

        return new EmployeeDay(holderUserId, names.TryGetValue(holderUserId, out var n) ? n : ("#" + holderUserId), day,
            decimal.Round(opening, 2), decimal.Round(inSum, 2), decimal.Round(outSum, 2),
            decimal.Round(opening + inSum - outSum, 2),
            today.Select(m => new DayRow(m.OccurredAtUtc, m.Direction == LedgerDirection.In ? "داخل" : "خارج",
                m.Amount, m.Category, m.Description, m.TransferId, m.ProofPath, m.Id)).ToList(),
            methods, proofs);
    }

    public static string MethodName(string method) => method switch
    {
        "wallet" => "محفظة إلكترونية",
        "insta" => "إنستاباي",
        "sub" => "اشتراك",
        _ => "نقدي"
    };

    /// <summary>
    /// مستند «تسليم نقدية»: صفّان بنفس transferId — خارج من الموظف وداخل إلى خزينة الفرع.
    /// يُسجَّل مباشرة بلا موافقة (إلا إن شُغّل مفتاح الموافقة)، ولأن الصفّين على نفس حساب الفرع فلا قيد لهما.
    /// </summary>
    /// <summary>
    /// تحويل داخلي بين أفراد المكتب الواحد: تنتقل العهدة من موظف إلى آخر في نفس المكتب،
    /// بلا أي حركة خزينة ولا قيد يومية (صفّان يتقاصّان في كشف الحائزين)، ويُسجَّل في كشف الاثنين
    /// وسطر تدقيق باسم المنفّذ.
    /// </summary>
    public Task<OperationResult<string>> TransferBetweenEmployeesAsync(Actor actor, int fromUserId, int toUserId,
        decimal amount, string? method, DateTime? occurredAtUtc, string? note, CancellationToken ct = default)
        => TransferBetweenEmployeesAsync(actor, fromUserId, toUserId,
            method is "محفظة" ? 0m : amount, method is "محفظة" ? amount : 0m, method is "إنستاباي" ? amount : 0m,
            occurredAtUtc, note, ct);

    /// <summary>تحويل العهدة بثلاث خانات مبالغ (نقدي/محفظة/إنستاباي) — صفّان لكل طريقة.</summary>
    public async Task<OperationResult<string>> TransferBetweenEmployeesAsync(Actor actor, int fromUserId, int toUserId,
        decimal cash, decimal wallet, decimal insta, DateTime? occurredAtUtc, string? note, CancellationToken ct = default)
    {
        var amount = decimal.Round(cash + wallet + insta, 2);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<string>.Fail("التحويل بين الموظفين من صلاحية المحاسب أو المدير أو المالك.", "forbidden");
        if (amount <= 0m) return OperationResult<string>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        if (fromUserId == toUserId) return OperationResult<string>.Fail("اختر موظفين مختلفين.", "same_employee");

        var from = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == fromUserId, ct);
        var to = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == toUserId, ct);
        if (from is null || to is null) return OperationResult<string>.Fail("أحد الموظفين غير موجود.", "not_found");
        if (from.OfficeId is null || from.OfficeId != to.OfficeId)
            return OperationResult<string>.Fail("التحويل بين موظفين في المكتب نفسه فقط.", "different_office");
        if (!actor.CanAccessOffice(from.OfficeId.Value))
            return OperationResult<string>.Fail("هذا المكتب ليس من مكاتبك.", "forbidden_office");

        var holding = (await HoldingsAsync(ct)).FirstOrDefault(h => h.HolderUserId == fromUserId)?.Holding ?? 0m;
        if (amount > holding + 0.004m)
            return OperationResult<string>.Fail($"المبلغ أكبر من الذي بيده ({Fmt.Money(holding)}).", "over_transfer");

        var now = _clock.UtcNow;
        var when = occurredAtUtc ?? now;
        var transferId = $"EE-{now:yyyyMMddHHmmss}-{fromUserId}-{toUserId}";
        var text = string.IsNullOrWhiteSpace(note) ? "تحويل عهدة بين موظفين" : note!.Trim();

        // صفّان لكل طريقة مبالغ (نقدي/محفظة/إنستاباي) — لا تخرج من المكتب ولا قيد لها.
        var parts = new List<(decimal Value, string Method, string Label)>
        {
            (decimal.Round(cash, 2), "cash", "نقدي"),
            (decimal.Round(wallet, 2), "wallet", "محفظة إلكترونية"),
            (decimal.Round(insta, 2), "insta", "إنستاباي")
        }.Where(x => x.Value > 0).ToList();
        foreach (var part in parts)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = when,
                Direction = LedgerDirection.Out,
                Amount = part.Value,
                Method = part.Method,
                Category = EmployeeTransferCategory,
                Description = $"{text} — من الحائز #{fromUserId} إلى #{toUserId} · {part.Label}",
                UserId = actor.UserId,
                EmployeeId = fromUserId,
                TransferId = transferId,
                ReferenceNumber = transferId,
                OfficeId = null
            });
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = when,
                Direction = LedgerDirection.In,
                Amount = part.Value,
                Method = part.Method,
                Category = EmployeeTransferCategory,
                Description = $"{text} — استلم من الحائز #{fromUserId} · {part.Label}",
                UserId = actor.UserId,
                EmployeeId = toUserId,
                TransferId = transferId,
                ReferenceNumber = transferId,
                OfficeId = null
            });
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحويل بين الموظفين", "Treasury", transferId,
            $"من #{fromUserId} إلى #{toUserId} — {string.Join(" + ", parts.Select(p => Fmt.Money(p.Value) + " " + p.Label))} — إثبات {transferId}");

        var whenText = Fmt.DateTime12(when);
        if (_notifications is not null)
        {
        await _notifications.AddAsync(toUserId, "transfer", "استلمت عهدة",
            $"استلمت من {from.FullName} مبلغ {string.Join(" + ", parts.Select(p => Fmt.Money(p.Value) + " " + p.Label))} في {whenText} — إثبات {transferId}", "treasury", transferId, ct);
        await _notifications.AddAsync(fromUserId, "transfer", "سلّمت عهدة",
            $"سلّمت إلى {to.FullName} مبلغ {string.Join(" + ", parts.Select(p => Fmt.Money(p.Value) + " " + p.Label))} في {whenText} — إثبات {transferId}", "treasury", transferId, ct);
        }
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(transferId);
    }

    public async Task<OperationResult<string>> DeliverAsync(Actor actor, int holderUserId, int officeId,
        decimal amount, string? note, CancellationToken ct = default, string? proofPath = null)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<string>.Fail("تسليم النقدية من صلاحية المحاسب أو المدير أو المالك.", "forbidden");
        if (amount <= 0m) return OperationResult<string>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        if (!actor.CanAccessOffice(officeId))
            return OperationResult<string>.Fail("لا يمكنك التسليم على مكتب آخر.", "forbidden_office");

        var holding = (await HoldingsAsync(ct)).FirstOrDefault(h => h.HolderUserId == holderUserId)?.Holding ?? 0m;
        if (amount > holding + 0.004m)
            return OperationResult<string>.Fail($"المبلغ أكبر من الذي بيده ({Fmt.Money(holding)}).", "over_delivery");

        var now = _clock.UtcNow;
        var transferId = $"TR-{now:yyyyMMddHHmmss}-{holderUserId}";
        var text = string.IsNullOrWhiteSpace(note) ? "تسليم نقدية إلى خزينة الفرع" : note!.Trim();

        _db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = LedgerDirection.Out,
            Amount = decimal.Round(amount, 2),
            Category = DeliveryCategory,
            Description = $"{text} — خارج من الموظف",
            UserId = actor.UserId,
            EmployeeId = holderUserId,
            TransferId = transferId,
            ProofPath = proofPath,
            ReferenceNumber = transferId,
            OfficeId = officeId
        });
        _db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = LedgerDirection.In,
            Amount = decimal.Round(amount, 2),
            Category = DeliveryCategory,
            Description = $"{text} — داخل إلى خزينة الفرع",
            UserId = actor.UserId,
            EmployeeId = null,
            TransferId = transferId,
            ProofPath = proofPath,
            ReferenceNumber = transferId,
            OfficeId = officeId
        });
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تسليم نقدية", "Treasury", transferId,
            $"من الحائز #{holderUserId} إلى مكتب #{officeId} — {Fmt.Money(amount)} — إثبات {transferId}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(transferId);
    }
}
