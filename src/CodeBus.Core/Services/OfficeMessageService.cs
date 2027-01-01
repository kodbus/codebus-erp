using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// محادثة المكاتب الداخلية (أمر المالك ٢٦ ديسمبر). قواعد ثابتة:
/// لا حذف لأي رسالة (الإلغاء بحالة) · مصدر بيانات واحد يظهر في كل الشاشات فورًا ·
/// الصلاحيات حسب مكتب الموظف: المالك والمدير يريان الكل، والمكتب يرى ما يخصه فقط ·
/// بلا أي خدمة خارجية.
/// </summary>
public sealed class OfficeMessageService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public OfficeMessageService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public static readonly (string Key, string Label)[] Groups =
    {
        ("said", "مجموعة الصعيد"),
        ("cairo", "مجموعة القاهرة"),
        ("all", "كل المكاتب")
    };

    /// <summary>
    /// المكتب الرئيسي: مكتب الشركة الذي يُرسَل باسمه حين لا يكون للمستخدم مكتب (المالك).
    /// يُختار بالرمز OF1/OFF-01 ثم بأصغر رقم مكتب. لا يغيّر ربط أي حساب.
    /// </summary>
    public async Task<Office?> MainOfficeAsync(CancellationToken ct = default)
    {
        var offices = await _db.Offices.AsNoTracking().Where(o => o.IsActive).OrderBy(o => o.Id).ToListAsync(ct);
        return offices.FirstOrDefault(o => o.Code is not null && (o.Code.Equals("OF1", StringComparison.OrdinalIgnoreCase) || o.Code.Equals("OFF-01", StringComparison.OrdinalIgnoreCase)))
            ?? offices.FirstOrDefault();
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS OfficeMessages (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, FromOfficeId INTEGER NOT NULL DEFAULT 0, FromOfficeName TEXT NULL,
  FromUserId INTEGER NOT NULL DEFAULT 0, FromUserName TEXT NOT NULL DEFAULT '', ToOfficeId INTEGER NULL,
  ToOfficeName TEXT NULL, ToGroup TEXT NULL, Kind TEXT NOT NULL DEFAULT 'message', TripId INTEGER NULL, BusId INTEGER NULL,
  Body TEXT NOT NULL DEFAULT '', SentAtUtc TEXT NOT NULL, Status TEXT NOT NULL DEFAULT 'sent',
  CanceledAtUtc TEXT NULL, CanceledByName TEXT NULL, CancelReason TEXT NULL);", ct);
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS OfficeMessageReads (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, MessageId INTEGER NOT NULL DEFAULT 0,
  OfficeId INTEGER NOT NULL DEFAULT 0, UserId INTEGER NOT NULL DEFAULT 0, UserName TEXT NULL,
  ReadAtUtc TEXT NOT NULL);", ct);
        }
        catch { /* القاعدة الحيّة تُنشئها في DatabaseInitializer */ }
    }

    public sealed record Row(int Id, string FromOffice, string FromUser, string Target, string? TripCode, string? BusNumber,
        string Body, DateTime SentAtUtc, string Status, bool IsMine, bool IsRead, string? CanceledByName, string? CancelReason)
    {
        public string StatusName => Status == "canceled" ? "ملغاة" : "مرسلة";
    }

    /// <summary>هل تصل الرسالة إلى هذا المكتب؟ (مكتب بعينه، أو مجموعته، أو «الكل»).</summary>
    private static bool Reaches(OfficeMessage m, int? officeId, string? officeGroup)
    {
        if (m.ToOfficeId is int to) return officeId == to;
        var g = (m.ToGroup ?? "").ToLowerInvariant();
        if (g == "all") return true;
        return !string.IsNullOrWhiteSpace(officeGroup) && string.Equals(g, officeGroup, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>صندوق الرسائل: المالك/المدير يرى الكل، والمكتب يرى الوارد إليه والصادر منه.</summary>
    public async Task<IReadOnlyList<Row>> InboxAsync(Actor actor, bool onlyMine = false, CancellationToken ct = default, string? kind = null)
    {
        await EnsureTablesAsync(ct);
        var all = await _db.OfficeMessages.AsNoTracking().OrderByDescending(m => m.Id).Take(500).ToListAsync(ct);
        var reads = await _db.OfficeMessageReads.AsNoTracking().ToListAsync(ct);
        var officeGroup = actor.OfficeId is int oid
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == oid).Select(o => o.Group).FirstOrDefaultAsync(ct)
            : null;

        var visible = actor.SeesAllOffices
            ? all
            : all.Where(m => m.FromOfficeId == actor.OfficeId || Reaches(m, actor.OfficeId, officeGroup)).ToList();
        if (onlyMine) visible = visible.Where(m => m.FromOfficeId == actor.OfficeId).ToList();
        if (kind is not null) visible = visible.Where(m => (m.Kind ?? "message") == kind).ToList();

        return visible.Select(m => new Row(m.Id, m.FromOfficeName ?? "—", m.FromUserName,
            m.ToOfficeId is not null ? (m.ToOfficeName ?? "مكتب") : OfficeMessage.GroupName(m.ToGroup),
            null, null, m.Body, m.SentAtUtc, m.StatusCode, m.FromOfficeId == actor.OfficeId,
            reads.Any(r => r.MessageId == m.Id && r.OfficeId == (actor.OfficeId ?? 0)),
            m.CanceledByName, m.CancelReason)).ToList();
    }

    /// <summary>عدد غير المقروء للمكتب الحالي (شارة القائمة). المالك/المدير: الرسائل غير المقروءة لمكتبه إن كان له مكتب.</summary>
    public async Task<int> UnreadAsync(Actor actor, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (actor.OfficeId is not int officeId) return 0;
        var group = await _db.Offices.AsNoTracking().Where(o => o.Id == officeId).Select(o => o.Group).FirstOrDefaultAsync(ct);
        var msgs = await _db.OfficeMessages.AsNoTracking()
            .Where(m => m.Status == "sent" && m.FromOfficeId != officeId).ToListAsync(ct);
        var readIds = await _db.OfficeMessageReads.AsNoTracking()
            .Where(r => r.OfficeId == officeId).Select(r => r.MessageId).ToListAsync(ct);
        return msgs.Count(m => Reaches(m, officeId, group) && !readIds.Contains(m.Id));
    }

    public async Task<(bool Ok, string Message)> SendAsync(Actor actor, int? toOfficeId, string? toGroup,
        int? tripId, int? busId, string? body, CancellationToken ct = default, string kind = "message")
    {
        await EnsureTablesAsync(ct);
        // المالك والمدير يخاطبان أي مكتب ولو لم يكن لأحدهما مكتب: تُرسَل باسم المكتب الرئيسي (طلب المالك ٢٧ ديسمبر).
        // المنع يبقى لمن لا مكتب له ولا يرى كل المكاتب (موظف غير مربوط بمكتب).
        int fromOfficeId;
        if (actor.OfficeId is int ownOffice) fromOfficeId = ownOffice;
        else if (actor.SeesAllOffices)
        {
            var main = await MainOfficeAsync(ct);
            if (main is null) return (false, "لا يوجد مكتب رئيسي في النظام — أضف مكتبًا أولًا.");
            fromOfficeId = main.Id;
        }
        else return (false, "لا مكتب لهذا المستخدم — لا يمكن إرسال رسالة.");
        var text = (body ?? string.Empty).Trim();
        if (text.Length < 2) return (false, "نص الرسالة مطلوب.");
        if (text.Length > 2000) return (false, "الرسالة طويلة — ٢٠٠٠ حرف كحد أقصى.");
        var g = (toGroup ?? string.Empty).Trim().ToLowerInvariant();
        var validGroup = Groups.Any(x => x.Key == g);
        if (toOfficeId is null && !validGroup) return (false, "اختر مكتبًا أو مجموعة.");
        if (toOfficeId is int to && to == fromOfficeId && actor.OfficeId is not null)
            return (false, "الرسالة إلى مكتبك نفسه — اختر مكتبًا آخر أو مجموعة.");

        var fromOffice = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == fromOfficeId, ct);
        var toOffice = toOfficeId is int t ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == t, ct) : null;
        if (toOfficeId is not null && toOffice is null) return (false, "المكتب المطلوب غير موجود.");
        if (tripId is int trip && !await _db.Trips.AnyAsync(x => x.Id == trip, ct)) return (false, "الرحلة غير موجودة.");
        if (busId is int bus && !await _db.Buses.AnyAsync(x => x.Id == bus, ct)) return (false, "الحافلة غير موجودة.");

        var msg = new OfficeMessage
        {
            FromOfficeId = fromOfficeId,
            FromOfficeName = fromOffice?.Name,
            FromUserId = actor.UserId,
            FromUserName = actor.UserName,
            ToOfficeId = toOfficeId,
            ToOfficeName = toOffice?.Name,
            ToGroup = toOfficeId is null ? g : null,
            TripId = tripId,
            BusId = busId,
            Kind = kind == "announcement" ? "announcement" : "message",
            Body = text,
            SentAtUtc = _clock.UtcNow,
            Status = "sent"
        };
        _db.OfficeMessages.Add(msg);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "رسالة بين المكاتب", "OfficeMessage", msg.Id.ToString(),
            $"من {fromOffice?.Name ?? "—"} إلى {(toOffice?.Name ?? OfficeMessage.GroupName(g))} — {text[..Math.Min(text.Length, 80)]}");
        await _db.SaveChangesAsync(ct);
        return (true, "أُرسلت الرسالة.");
    }

    /// <summary>«تم الاطلاع» للمكتب الحالي — يُسجَّل مرة واحدة لكل مكتب.</summary>
    public async Task<bool> MarkReadAsync(Actor actor, int messageId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (actor.OfficeId is not int officeId) return false;
        if (await _db.OfficeMessageReads.AnyAsync(r => r.MessageId == messageId && r.OfficeId == officeId, ct)) return true;
        if (!await _db.OfficeMessages.AnyAsync(m => m.Id == messageId, ct)) return false;
        _db.OfficeMessageReads.Add(new OfficeMessageRead
        {
            MessageId = messageId, OfficeId = officeId, UserId = actor.UserId,
            UserName = actor.UserName, ReadAtUtc = _clock.UtcNow
        });
        await _db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>إلغاء بحالة لا بحذف — يبقى السطر ويظهر «ملغاة» مع السبب.</summary>
    public async Task<(bool Ok, string Message)> CancelAsync(Actor actor, int messageId, string? reason, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var m = await _db.OfficeMessages.FirstOrDefaultAsync(x => x.Id == messageId, ct);
        if (m is null) return (false, "الرسالة غير موجودة.");
        if (m.StatusCode == "canceled") return (false, "الرسالة ملغاة بالفعل.");
        if (!actor.SeesAllOffices && m.FromOfficeId != actor.OfficeId) return (false, "لا تلغي رسالة مكتب آخر.");
        if (string.IsNullOrWhiteSpace(reason)) return (false, "سبب الإلغاء مطلوب.");
        m.Status = "canceled";
        m.CanceledAtUtc = _clock.UtcNow;
        m.CanceledByName = actor.UserName;
        m.CancelReason = reason.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء رسالة بين المكاتب", "OfficeMessage", m.Id.ToString(), $"السبب: {reason.Trim()}");
        await _db.SaveChangesAsync(ct);
        return (true, "أُلغيت الرسالة (بلا حذف).");
    }

    /// <summary>عدد المكاتب التي اطّلعت على الرسالة/الإعلان.</summary>
    public async Task<int> ReadCountAsync(int messageId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.OfficeMessageReads.CountAsync(r => r.MessageId == messageId, ct);
    }

    /// <summary>من قرأ ومن لم يقرأ — للإدارة.</summary>
    public async Task<IReadOnlyList<(string Office, DateTime? ReadAtUtc, string? User)>> ReadStatusAsync(int messageId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var m = await _db.OfficeMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == messageId, ct);
        if (m is null) return Array.Empty<(string, DateTime?, string?)>();
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().Where(o => o.IsActive).ToListAsync(ct));
        var reads = await _db.OfficeMessageReads.AsNoTracking().Where(r => r.MessageId == messageId).ToListAsync(ct);
        var targets = m.ToOfficeId is int to
            ? offices.Where(o => o.Id == to).ToList()
            : m.ToGroup?.ToLowerInvariant() switch
            {
                "said" => offices.Where(o => o.Group == "said").ToList(),
                "cairo" => offices.Where(o => o.Group == "cairo").ToList(),
                _ => offices
            };
        return targets.Select(o =>
        {
            var r = reads.FirstOrDefault(x => x.OfficeId == o.Id);
            return (o.Name, r?.ReadAtUtc, r?.UserName);
        }).ToList();
    }
}
