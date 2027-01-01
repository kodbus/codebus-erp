using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الإعلان الإداري (أمر المالك ٢٩ ديسمبر): إنشاء وإخفاء وقراءة وعدّاد.
/// لا حذف إطلاقًا: الإخفاء يبقي الصف وسجل من أخفاه، والقراءات تبقى كاملة.
/// </summary>
public class AnnouncementService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AnnouncementService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public const int MaxTitle = 200;
    public const int MaxBody = 2000;

    public sealed record ActiveRow(int Id, string Title, string Body, string AuthorName, DateTime CreatedAtUtc);
    public sealed record AdminRow(int Id, string Title, string Body, string AuthorName, DateTime CreatedAtUtc,
        bool Active, string? HiddenByName, DateTime? HiddenAtUtc, int Readers, int OfficesTotal);
    public sealed record ReadRow(string UserName, string? OfficeName, DateTime ReadAtUtc);
    public sealed record OfficeRow(string OfficeName, bool Read, DateTime? ReadAtUtc, string? ReaderName);

    public async Task<OperationResult<int>> CreateAsync(Actor actor, string? title, string? body, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<int>.Fail("الإعلان الإداري من صلاحية المالك أو المدير فقط.", "forbidden");
        var t = (title ?? "").Trim();
        var b = (body ?? "").Trim();
        if (t.Length == 0) return OperationResult<int>.Fail("عنوان الإعلان مطلوب.", "title_required");
        if (b.Length == 0) return OperationResult<int>.Fail("نص الإعلان مطلوب.", "body_required");
        if (t.Length > MaxTitle) return OperationResult<int>.Fail($"العنوان أطول من {MaxTitle} حرف.", "title_long");
        if (b.Length > MaxBody) return OperationResult<int>.Fail($"النص أطول من {MaxBody} حرف.", "body_long");

        var a = new Announcement
        {
            Title = t, Body = b, Audience = "all",
            AuthorUserId = actor.UserId, AuthorName = actor.UserName,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.Announcements.Add(a);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "نشر إعلان إداري", "Announcement", a.Id.ToString(), $"«{t}» — جمهور: كل المكاتب");
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(a.Id);
    }

    public async Task<OperationResult<bool>> HideAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<bool>.Fail("إخفاء الإعلان من صلاحية المالك أو المدير فقط.", "forbidden");
        var a = await _db.Announcements.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return OperationResult<bool>.Fail("الإعلان غير موجود.", "not_found");
        if (a.HiddenAtUtc is not null) return OperationResult<bool>.Ok(true);
        a.HiddenAtUtc = _clock.UtcNow;
        a.HiddenByUserId = actor.UserId;
        a.HiddenByName = actor.UserName;
        _audit.Log(actor, "إخفاء إعلان إداري", "Announcement", a.Id.ToString(), $"«{a.Title}» — بقي سجله وقراءاته");
        await _db.SaveChangesAsync(ct);
        return OperationResult<bool>.Ok(true);
    }

    /// <summary>أحدث إعلان نشط يراه هذا المستخدم — يُعرض شريطًا أعلى كل شاشة.</summary>
    public async Task<ActiveRow?> ActiveForAsync(Actor actor, CancellationToken ct = default)
    {
        var a = await _db.Announcements.AsNoTracking()
            .Where(x => x.HiddenAtUtc == null)
            .OrderByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
        return a is null ? null : new ActiveRow(a.Id, a.Title, a.Body, a.AuthorName, a.CreatedAtUtc);
    }

    /// <summary>تسجيل قراءة المستخدم للإعلان (مرة واحدة لكل مستخدم).</summary>
    public async Task MarkReadAsync(Actor actor, int id, string? officeName, CancellationToken ct = default)
    {
        var exists = await _db.AnnouncementReads.AnyAsync(r => r.AnnouncementId == id && r.UserId == actor.UserId, ct);
        if (exists) return;
        _db.AnnouncementReads.Add(new AnnouncementRead
        {
            AnnouncementId = id, UserId = actor.UserId, UserName = actor.UserName,
            OfficeId = actor.OfficeId, OfficeName = officeName, ReadAtUtc = _clock.UtcNow
        });
        try { await _db.SaveChangesAsync(ct); } catch (DbUpdateException) { /* قراءة مكررة متزامنة */ }
    }

    public async Task<IReadOnlyList<AdminRow>> ListAsync(CancellationToken ct = default)
    {
        var offices = await _db.Offices.AsNoTracking().Where(o => o.IsActive).CountAsync(ct);
        var anns = await _db.Announcements.AsNoTracking().OrderByDescending(a => a.CreatedAtUtc).Take(100).ToListAsync(ct);
        var reads = await _db.AnnouncementReads.AsNoTracking().ToListAsync(ct);
        return anns.Select(a => new AdminRow(a.Id, a.Title, a.Body, a.AuthorName, a.CreatedAtUtc,
            a.HiddenAtUtc is null, a.HiddenByName, a.HiddenAtUtc,
            reads.Count(r => r.AnnouncementId == a.Id && r.OfficeId is not null),
            offices)).ToList();
    }

    public async Task<IReadOnlyList<ReadRow>> ReadersAsync(int id, CancellationToken ct = default) =>
        await _db.AnnouncementReads.AsNoTracking().Where(r => r.AnnouncementId == id)
            .OrderByDescending(r => r.ReadAtUtc)
            .Select(r => new ReadRow(r.UserName, r.OfficeName, r.ReadAtUtc)).ToListAsync(ct);

    /// <summary>عدّاد المكتب: كل مكتب نشط، هل قرأ الإعلان أم لا، ومن قرأ فيه.</summary>
    public async Task<IReadOnlyList<OfficeRow>> OfficesAsync(int id, CancellationToken ct = default)
    {
        var offices = await _db.Offices.AsNoTracking().Where(o => o.IsActive)
            .Select(o => new { o.Id, o.Name }).OrderBy(o => o.Name).ToListAsync(ct);
        var reads = await _db.AnnouncementReads.AsNoTracking()
            .Where(r => r.AnnouncementId == id && r.OfficeId != null).ToListAsync(ct);
        return offices.Select(o =>
        {
            var r = reads.FirstOrDefault(x => x.OfficeId == o.Id);
            return new OfficeRow(o.Name, r is not null, r?.ReadAtUtc, r?.UserName);
        }).ToList();
    }
}
