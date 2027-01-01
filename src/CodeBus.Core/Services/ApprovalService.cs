using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// وحدة الموافقات (أمر المالك ٢٤ ديسمبر): طلبات صرف وطلبات تسوية عهدة بموافقات متعددة المستويات
/// (١ أو ٣ أو ٥). الطلب المعلّق لا يُرحَّل ولا يمسّ الخزينة ولا اليومية، ولا يُرحَّل إلا باكتمال الموافقات.
/// </summary>
public sealed class ApprovalService
{
    public const string Disbursement = "disbursement";
    public const string Custody = "custody";

    public static readonly int[] AllowedLevels = { 1, 3, 5 };

    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public ApprovalService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public static string KindName(string kind) => kind == Custody ? "تسوية عهدة" : "طلب صرف";

    public static string StatusName(string status) => status switch
    {
        "approved" => "معتمد",
        "rejected" => "مرفوض",
        "cancelled" => "ملغى",
        _ => "بانتظار الموافقة"
    };

    /// <summary>من يحق له اعتماد الطلبات: المالك والمدير والمحاسب.</summary>
    public static bool CanApprove(Role role) => role is Role.Owner or Role.Manager or Role.Accountant;

    public async Task<OperationResult<ApprovalRequest>> CreateAsync(Actor actor, string kind, string? title,
        decimal amount, int officeId, string? note, int requiredLevels, CancellationToken ct = default)
    {
        if (kind != Disbursement && kind != Custody)
            return OperationResult<ApprovalRequest>.Fail("نوع الطلب غير معروف.", "invalid_kind");
        if (!AllowedLevels.Contains(requiredLevels))
            return OperationResult<ApprovalRequest>.Fail("عدد الموافقات يجب أن يكون ١ أو ٣ أو ٥.", "invalid_levels");
        if (amount <= 0m)
            return OperationResult<ApprovalRequest>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        if (string.IsNullOrWhiteSpace(title))
            return OperationResult<ApprovalRequest>.Fail("اكتب بيان الطلب.", "invalid_title");
        if (!actor.CanAccessOffice(officeId))
            return OperationResult<ApprovalRequest>.Fail("لا يمكنك الطلب على مكتب آخر.", "forbidden_office");

        var now = _clock.UtcNow;
        var request = new ApprovalRequest
        {
            Kind = kind,
            Title = title!.Trim(),
            Amount = decimal.Round(amount, 2),
            OfficeId = officeId,
            RequestedByUserId = actor.UserId,
            RequestedByName = actor.UserName,
            RequestedAtUtc = now,
            Status = "pending",
            RequiredLevels = requiredLevels,
            ApprovalsCount = 0,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            Reference = $"AP-{now:yyyyMMddHHmmss}-{kind[..2].ToUpperInvariant()}"
        };
        _db.ApprovalRequests.Add(request);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب موافقة", "ApprovalRequest", request.Id.ToString(),
            $"{KindName(kind)} — {request.Title} — {Fmt.Money(request.Amount)} — يحتاج {requiredLevels} موافقة");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ApprovalRequest>.Ok(request);
    }

    /// <summary>اعتماد أو رفض. الاعتماد الأخير وحده هو ما يُرحّل المستند إلى الخزينة واليومية.</summary>
    public async Task<OperationResult<ApprovalRequest>> DecideAsync(Actor actor, int requestId, bool approve,
        string? note, CancellationToken ct = default)
    {
        if (!CanApprove(actor.Role))
            return OperationResult<ApprovalRequest>.Fail("الموافقة على الطلبات من صلاحية المالك أو المدير أو المحاسب.", "forbidden");

        var request = await _db.ApprovalRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null) return OperationResult<ApprovalRequest>.Fail("الطلب غير موجود.", "not_found");
        if (request.Status != "pending")
            return OperationResult<ApprovalRequest>.Fail($"الطلب {StatusName(request.Status)} ولا يقبل قرارًا جديدًا.", "not_pending");
        if (request.RequestedByUserId == actor.UserId)
            return OperationResult<ApprovalRequest>.Fail("لا يعتمد الموظف طلبه بنفسه.", "self_approval");
        if (!actor.CanAccessOffice(request.OfficeId))
            return OperationResult<ApprovalRequest>.Fail("الطلب يخص مكتبًا آخر.", "forbidden_office");

        var steps = await _db.ApprovalSteps.AsNoTracking().Where(s => s.RequestId == requestId).ToListAsync(ct);
        if (steps.Any(s => s.ApproverUserId == actor.UserId && s.Decision == "approved"))
            return OperationResult<ApprovalRequest>.Fail("اعتمدت هذا الطلب بالفعل؛ لا تُحسب الموافقة مرتين.", "duplicate_approval");

        var now = _clock.UtcNow;
        _db.ApprovalSteps.Add(new ApprovalStep
        {
            RequestId = request.Id,
            Level = steps.Count + 1,
            ApproverUserId = actor.UserId,
            ApproverName = actor.UserName,
            Decision = approve ? "approved" : "rejected",
            DecidedAtUtc = now,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim()
        });

        if (!approve)
        {
            request.Status = "rejected";
            request.DecisionNote = string.IsNullOrWhiteSpace(note) ? "مرفوض" : note!.Trim();
            _audit.Log(actor, "رفض طلب", "ApprovalRequest", request.Id.ToString(), $"{KindName(request.Kind)} — {request.Title}");
            await _db.SaveChangesAsync(ct);
            return OperationResult<ApprovalRequest>.Ok(request);
        }

        request.ApprovalsCount = steps.Count + 1;
        if (request.ApprovalsCount < request.RequiredLevels)
        {
            _audit.Log(actor, "موافقة جزئية", "ApprovalRequest", request.Id.ToString(),
                $"{KindName(request.Kind)} — {request.Title} — {request.ApprovalsCount}/{request.RequiredLevels}");
            await _db.SaveChangesAsync(ct);
            return OperationResult<ApprovalRequest>.Ok(request);
        }

        // اكتملت الموافقات: يُرحَّل المستند الآن — حركة خزينة «خارج» فيُنشئ لها النظام قيده تلقائيًا.
        request.Status = "approved";
        request.DecisionNote = string.IsNullOrWhiteSpace(note) ? "اعتُمد" : note!.Trim();
        request.PostedAtUtc = now;
        var movement = new TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = LedgerDirection.Out,
            Amount = request.Amount,
            Method = "cash",
            Category = request.Kind == Custody ? "تسوية عهدة" : "صرف معتمد",
            Description = $"{KindName(request.Kind)} {request.Reference} — {request.Title}",
            UserId = actor.UserId,
            ReferenceNumber = request.Reference,
            OfficeId = request.OfficeId
        };
        _db.TreasuryTransactions.Add(movement);
        await _db.SaveChangesAsync(ct);
        request.TreasuryTransactionId = movement.Id;
        _audit.Log(actor, "اعتماد طلب وترحيله", "ApprovalRequest", request.Id.ToString(),
            $"{KindName(request.Kind)} — {request.Title} — {Fmt.Money(request.Amount)} — حركة خزينة #{movement.Id}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ApprovalRequest>.Ok(request);
    }

    public sealed record Counters(int All, int AwaitingMe, int Mine, int Pending, int Finished);

    public sealed record ApprovalRow(ApprovalRequest Request, IReadOnlyList<ApprovalStep> Steps, bool CanDecide, bool AlreadyApproved);

    /// <summary>التبويبات: الكل · بانتظار موافقتي · طلباتي · المنتظرة · المنتهية.</summary>
    public async Task<(Counters Counters, IReadOnlyList<ApprovalRow> Rows)> ListAsync(Actor actor, string tab, CancellationToken ct = default)
    {
        var requests = await _db.ApprovalRequests.AsNoTracking().OrderByDescending(r => r.Id).ToListAsync(ct);
        if (!actor.SeesAllOffices && actor.OfficeId is int office)
            requests = requests.Where(r => r.OfficeId == office).ToList();
        var ids = requests.Select(r => r.Id).ToList();
        var steps = ids.Count == 0
            ? new List<ApprovalStep>()
            : await _db.ApprovalSteps.AsNoTracking().Where(s => ids.Contains(s.RequestId)).ToListAsync(ct);

        var mine = requests.Where(r => r.RequestedByUserId == actor.UserId).ToList();
        var awaiting = requests.Where(r => r.Status == "pending" && r.RequestedByUserId != actor.UserId
            && CanApprove(actor.Role)
            && !steps.Any(s => s.RequestId == r.Id && s.ApproverUserId == actor.UserId && s.Decision == "approved")).ToList();
        var pending = requests.Where(r => r.Status == "pending").ToList();
        var finished = requests.Where(r => r.Status != "pending").ToList();
        var counters = new Counters(requests.Count, awaiting.Count, mine.Count, pending.Count, finished.Count);

        var chosen = tab switch
        {
            "awaiting" => awaiting,
            "mine" => mine,
            "pending" => pending,
            "finished" => finished,
            _ => requests
        };

        var rows = chosen.Select(r =>
        {
            var mineSteps = steps.Where(s => s.RequestId == r.Id).OrderBy(s => s.Level).ToList();
            var approvedByMe = mineSteps.Any(s => s.ApproverUserId == actor.UserId && s.Decision == "approved");
            var canDecide = r.Status == "pending" && CanApprove(actor.Role) && r.RequestedByUserId != actor.UserId && !approvedByMe;
            return new ApprovalRow(r, mineSteps, canDecide, approvedByMe);
        }).ToList();
        return (counters, rows);
    }
}
