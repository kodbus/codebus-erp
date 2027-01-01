using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تعليقات الرحلات (أمر المالك ٢٩ ديسمبر): المدير والمحاسب وكل مكتب يكتبون، مع الاسم والمكتب والوقت،
/// وعدّاد على كرت الرحلة، وعلامة «جديد» للمدير. لا حذف نهائي: علامة «حُدفت» تبقى في مكانها.
/// </summary>
public class TripCommentService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public TripCommentService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    public const int MaxLength = 1000;

    public sealed record Row(int Id, string Author, string? Office, DateTime AtUtc, string Body, bool Deleted, bool Mine, bool CanDelete);

    public async Task<OperationResult<int>> AddAsync(Actor actor, int tripId, string? body, CancellationToken ct = default)
    {
        var text = (body ?? "").Trim();
        if (text.Length == 0) return OperationResult<int>.Fail("التعليق فارغ.", "empty");
        if (text.Length > MaxLength) return OperationResult<int>.Fail($"التعليق أطول من {MaxLength} حرف.", "too_long");
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<int>.Fail("الرحلة غير موجودة.", "not_found");
        // نطاق المكتب: المكتب لا يعلّق على رحلة ليست له، والمدير والمالك والمحاسب على الكل.
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Accountant)
            && actor.OfficeId is int oid && trip.OfficeId != oid)
            return OperationResult<int>.Fail("هذه الرحلة ليست لمكتبك.", "forbidden");

        var officeName = actor.OfficeId is int oid2
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == oid2).Select(o => o.Name).FirstOrDefaultAsync(ct)
            : null;

        var c = new TripComment
        {
            TripId = tripId,
            AuthorUserId = actor.UserId,
            AuthorName = actor.Role == Role.Owner ? "محمود أحمد الكودي"
                        : (string.IsNullOrWhiteSpace(actor.UserName) ? "مستخدم" : actor.UserName!),
            OfficeId = actor.OfficeId,
            OfficeName = officeName,
            Body = text,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.TripComments.Add(c);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تعليق على رحلة", "Trip", tripId.ToString(), $"رحلة {trip.Code}: {Truncate(text, 80)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(c.Id);
    }

    public async Task<IReadOnlyList<Row>> ListAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var rows = await _db.TripComments.AsNoTracking().Where(c => c.TripId == tripId)
            .OrderBy(c => c.CreatedAtUtc).ToListAsync(ct);
        return rows.Select(c => new Row(c.Id, c.AuthorName, c.OfficeName, c.CreatedAtUtc,
            c.IsDeleted ? string.Empty : c.Body, c.IsDeleted,
            c.AuthorUserId == actor.UserId,
            !c.IsDeleted && (c.AuthorUserId == actor.UserId || actor.Role is Role.Owner or Role.Manager))).ToList();
    }

    /// <summary>عدّاد التعليقات لكل رحلة — يُعرض على كرت الرحلة.</summary>
    public async Task<Dictionary<int, int>> CountsAsync(IEnumerable<int> tripIds, CancellationToken ct = default)
    {
        var ids = tripIds.ToList();
        if (ids.Count == 0) return new Dictionary<int, int>();
        return await _db.TripComments.AsNoTracking()
            .Where(c => ids.Contains(c.TripId) && c.DeletedAtUtc == null)
            .GroupBy(c => c.TripId)
            .Select(g => new { TripId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TripId, x => x.Count, ct);
    }

    public async Task<OperationResult<bool>> DeleteAsync(Actor actor, int id, CancellationToken ct = default)
    {
        var c = await _db.TripComments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return OperationResult<bool>.Fail("التعليق غير موجود.", "not_found");
        if (c.AuthorUserId != actor.UserId && actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<bool>.Fail("لا تملك حذف تعليق غيرك.", "forbidden");
        if (c.DeletedAtUtc is not null) return OperationResult<bool>.Ok(true);
        c.DeletedAtUtc = _clock.UtcNow;
        c.DeletedByUserId = actor.UserId;
        c.DeletedByName = actor.UserName;
        _audit.Log(actor, "حذف تعليق رحلة", "Trip", c.TripId.ToString(), $"حُذف تعليق #{c.Id}: {Truncate(c.Body, 60)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<bool>.Ok(true);
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
