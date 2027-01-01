using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// بند ٨: تنبيهات المالك عند حدث حسّاس — إلغاء تذكرة، فرق خزنة، تعديل سعر، فتح قفل حساب، فشل نسخة.
/// كل تنبيه يُخزَّن (ملحق لا يُحذف) ويُعرض في لوحة المالك. لا يرسل لجهة خارجية بعد.
/// </summary>
public class NotificationService
{
    public const int Keep = 500;
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public NotificationService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public sealed record Kind(string Key, string Arabic, string Severity);

    public static readonly Kind[] Kinds =
    {
        new("cancel", "إلغاء تذكرة", "warn"),
        new("treasury_diff", "فرق في الخزنة", "critical"),
        new("price_change", "تعديل سعر", "warn"),
        new("unlock", "فتح قفل حساب", "warn"),
        new("backup_fail", "فشل نسخة احتياطية", "critical"),
        new("nightly", "تقرير ليلي", "info"),
        new("weak_trip", "رحلة ضعيفة", "warn"),
        new("pretrip", "فحص ما قبل الإقلاع", "warn"),
        new("pretrip_critical", "فحص قبل الإقلاع — بند حرج", "critical"),
        new("petroapp", "بتروآب — الجلسة والسحب", "critical"),
        new("etrack", "تتبّع GPS — توقف المصدر", "critical"),
        new("trip_notice", "وصول حافلة أو تأخرها", "warn"),
        new("support", "طلب دعم من مكتب", "critical"),
        new("shift_close", "تنبيه قبل تقفيل الوردية", "warn")
    };

    public static string ArabicOf(string kind) => Kinds.FirstOrDefault(k => k.Key == kind)?.Arabic ?? kind;

    /// <summary>
    /// نطاق رؤية الإشعارات: المالك يرى الكل، والمدير يرى أحداث مكاتبه فقط (ونطاقه من شاشة الصلاحيات).
    /// حدث بلا مكتب (مثل فشل نسخة احتياطية) لا يراه إلا المالك.
    /// </summary>
    public sealed record Scope(bool All, IReadOnlyList<int> OfficeIds)
    {
        public static Scope For(Role role, string? scopeCsv, int? ownOfficeId)
        {
            if (role == Role.Owner) return new Scope(true, Array.Empty<int>());
            var ids = new List<int>();
            foreach (var part in (scopeCsv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (int.TryParse(part, out var v) && !ids.Contains(v)) ids.Add(v);
            if (ids.Count == 0 && ownOfficeId is int o) ids.Add(o);
            // مدير بلا مكتب محدد وبلا نطاق: يرى كل المكاتب كما يراه بقية البرنامج (SeesAllOffices)،
            // فلا تبقى لوحة إشعاراته فارغة بلا سبب.
            if (ids.Count == 0 && role == Role.Manager) return new Scope(true, Array.Empty<int>());
            return new Scope(false, ids);
        }

        public bool CanSee(int? officeId) => All || (officeId is int id && OfficeIds.Contains(id));
    }

    /// <summary>يقيّد تنبيها. لا يرمي أبدًا: فشل التنبيه لا يُسقط العملية الأصلية.</summary>
    public Task RaiseAsync(string kind, string title, string detail, CancellationToken ct = default)
        => RaiseAsync(kind, title, detail, null, ct);

    /// <summary>تنبيه بمرجع الحدث (أمر المالك ٢٨ ديسمبر): يُفتح من الشاشة بضغطة على صاحبه.</summary>
    public Task RaiseAsync(string kind, string title, string detail, string? refType, int? refId, int? officeId = null, CancellationToken ct = default)
        => RaiseCoreAsync(kind, title, detail, officeId, refType, refId, ct);

    /// <summary>يقيّد تنبيها لمكتب معيّن (المدير يرى أحداث مكاتبه فقط).</summary>
    public Task RaiseAsync(string kind, string title, string detail, int? officeId, CancellationToken ct = default)
        => RaiseCoreAsync(kind, title, detail, officeId, null, null, ct);

    private async Task RaiseCoreAsync(string kind, string title, string detail, int? officeId, string? refType, int? refId, CancellationToken ct)
    {
        try
        {
            var severity = Kinds.FirstOrDefault(k => k.Key == kind)?.Severity ?? "info";
            _db.OwnerNotifications.Add(new OwnerNotification
            {
                AtUtc = _clock.UtcNow,
                Kind = kind,
                Title = title.Length > 200 ? title[..200] : title,
                Detail = detail,
                Severity = severity,
                OfficeId = officeId,
                RefType = refType,
                RefId = refId
            });
            await _db.SaveChangesAsync(ct);
        }
        catch
        {
            // التنبيه ليس أهم من العملية نفسها.
        }
    }

    public async Task<IReadOnlyList<OwnerNotification>> RecentAsync(int take = 100, string? kind = null, CancellationToken ct = default)
        => await RecentAsync(Scope.For(Role.Owner, null, null), take, kind, ct);

    public async Task<IReadOnlyList<OwnerNotification>> RecentAsync(Scope scope, int take = 100, string? kind = null, CancellationToken ct = default)
    {
        var q = _db.OwnerNotifications.AsNoTracking().AsQueryable();
        if (!scope.All)
        {
            var ids = scope.OfficeIds.ToList();
            q = ids.Count == 0 ? q.Where(n => false) : q.Where(n => n.OfficeId != null && ids.Contains(n.OfficeId!.Value));
        }
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(n => n.Kind == kind);
        return await q.OrderByDescending(n => n.Id).Take(Math.Clamp(take, 1, Keep)).ToListAsync(ct);
    }

    public async Task<int> UnreadCountAsync(CancellationToken ct = default)
        => await UnreadCountAsync(Scope.For(Role.Owner, null, null), ct);

    public async Task<int> UnreadCountAsync(Scope scope, CancellationToken ct = default)
    {
        var q = _db.OwnerNotifications.AsNoTracking().Where(n => n.ReadAtUtc == null);
        if (!scope.All)
        {
            var ids = scope.OfficeIds.ToList();
            q = ids.Count == 0 ? q.Where(n => false) : q.Where(n => n.OfficeId != null && ids.Contains(n.OfficeId!.Value));
        }
        return await q.CountAsync(ct);
    }

    public async Task MarkReadAsync(int id, CancellationToken ct = default)
    {
        var row = await _db.OwnerNotifications.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (row is null || row.ReadAtUtc is not null) return;
        row.ReadAtUtc = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
    }
}
