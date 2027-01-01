using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// متابعة العملاء (البند ٣٨): قائمة متابعة بمراحل ومواعيد إجراء تالٍ ومندوب مسؤول،
/// مع تمييز المتأخر عن المستحق اليوم وعن القادم. لا مال ولا قيود.
/// </summary>
public sealed class FollowUpService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public FollowUpService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record Row(CustomerFollowUp Item, bool Overdue, bool DueToday);

    /// <summary>مندوب يمكن إسناد المتابعة إليه (من المستخدمين النشطين).</summary>
    public sealed record Assignee(int Id, string Name);

    public async Task<List<Row>> ListAsync(Actor actor, string? stage, CancellationToken ct = default)
    {
        var q = _db.CustomerFollowUps.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(f => f.OfficeId == null || f.OfficeId == oid);
        if (!string.IsNullOrWhiteSpace(stage) && stage != "all") q = q.Where(f => f.Stage == stage);
        var rows = await q.OrderBy(f => f.Stage == "won" || f.Stage == "lost")
            .ThenBy(f => f.NextActionAtUtc == null).ThenBy(f => f.NextActionAtUtc).ThenBy(f => f.Name)
            .Take(300).ToListAsync(ct);
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        return rows.Select(f => new Row(f,
            f.NextActionAtUtc is DateTime d1 && d1.Date < today && f.Stage != "won" && f.Stage != "lost",
            f.NextActionAtUtc is DateTime d2 && d2.Date == today && f.Stage != "won" && f.Stage != "lost")).ToList();
    }

    public async Task<OperationResult<CustomerFollowUp>> CreateAsync(Actor actor, int? customerId, string? name, string? phone,
        string? stage, int? assignedUserId, string? nextAction, string? nextActionAt, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ViewTrips))
            return OperationResult<CustomerFollowUp>.Fail("إضافة المتابعات من صلاحية الموظفين.", "forbidden");
        var cleanName = (name ?? string.Empty).Trim();
        var cleanPhone = (phone ?? string.Empty).Trim();
        if (customerId is int cid && cid > 0)
        {
            var c = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cid, ct);
            if (c is null) return OperationResult<CustomerFollowUp>.Fail("العميل غير موجود.", "customer_not_found");
            if (cleanName.Length == 0) cleanName = c.FullName;
            if (cleanPhone.Length == 0) cleanPhone = c.Phone;
        }
        if (cleanName.Length < 2) return OperationResult<CustomerFollowUp>.Fail("اسم العميل مطلوب.", "invalid_name");
        var st = CustomerFollowUp.Stages.Contains(stage) ? stage! : "lead";

        DateTime? when = null;
        if (!string.IsNullOrWhiteSpace(nextActionAt) && DateTime.TryParse(nextActionAt, out var w)) when = w.Date;

        string? assignedName = null;
        if (assignedUserId is int auid && auid > 0)
            assignedName = await _db.Users.AsNoTracking().Where(u => u.Id == auid).Select(u => u.FullName).FirstOrDefaultAsync(ct);

        var f = new CustomerFollowUp
        {
            CustomerId = customerId is > 0 ? customerId : null,
            Name = cleanName,
            Phone = cleanPhone,
            Stage = st!,
            AssignedUserId = assignedUserId is > 0 ? assignedUserId : null,
            AssignedName = assignedName,
            NextActionAtUtc = when,
            NextAction = string.IsNullOrWhiteSpace(nextAction) ? null : nextAction!.Trim(),
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId,
            OfficeId = actor.OfficeId
        };
        _db.CustomerFollowUps.Add(f);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة متابعة عميل", "CustomerFollowUp", f.Id.ToString(), $"{f.Name} — {CustomerFollowUp.StageName(f.Stage)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CustomerFollowUp>.Ok(f);
    }

    public async Task<OperationResult<CustomerFollowUp>> UpdateAsync(Actor actor, int id, string? stage, string? nextAction,
        string? nextActionAt, string? note, int? assignedUserId, CancellationToken ct = default)
    {
        var f = await _db.CustomerFollowUps.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return OperationResult<CustomerFollowUp>.Fail("المتابعة غير موجودة.", "not_found");
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && f.OfficeId is int fo && fo != oid)
            return OperationResult<CustomerFollowUp>.Fail("المتابعة تتبع مكتبًا آخر.", "forbidden_office");

        if (!string.IsNullOrWhiteSpace(stage) && CustomerFollowUp.Stages.Contains(stage)) f.Stage = stage!;
        if (nextAction is not null) f.NextAction = string.IsNullOrWhiteSpace(nextAction) ? null : nextAction.Trim();
        if (nextActionAt is not null)
            f.NextActionAtUtc = DateTime.TryParse(nextActionAt, out var w) ? w.Date : (DateTime?)null;
        if (note is not null) f.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (assignedUserId is int auid && auid > 0)
        {
            f.AssignedUserId = auid;
            f.AssignedName = await _db.Users.AsNoTracking().Where(u => u.Id == auid).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        }
        f.LastTouchedAtUtc = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحديث متابعة عميل", "CustomerFollowUp", f.Id.ToString(), $"{f.Name} — {CustomerFollowUp.StageName(f.Stage)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CustomerFollowUp>.Ok(f);
    }
}
