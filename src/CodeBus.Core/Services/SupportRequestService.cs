using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// طلب دعم من المكتب للمكتب الرئيسي (أمر المالك ٢٦ ديسمبر — الفكرة ٦ من ست).
/// يُسجَّل بسطر تدقيق ويُرسل تنبيهًا للإدارة، ويُغلق بحالة لا بحذف.
/// </summary>
public sealed class SupportRequestService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public SupportRequestService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS SupportRequests (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, OfficeId INTEGER NOT NULL DEFAULT 0, OfficeName TEXT NULL,
  TripId INTEGER NULL, TripCode TEXT NULL, PassengerName TEXT NULL, Problem TEXT NULL, Phone TEXT NULL,
  Status TEXT NOT NULL DEFAULT 'open', AtUtc TEXT NOT NULL, ByUserId INTEGER NOT NULL DEFAULT 0,
  ByName TEXT NULL, AnsweredAtUtc TEXT NULL, AnsweredByName TEXT NULL, Answer TEXT NULL);", ct);
        }
        catch { /* القاعدة الحيّة تُنشئها في DatabaseInitializer */ }
    }

    /// <summary>
    /// نص طلب المساعدة السريع (أمر المالك ٢٨ ديسمبر): اسم الموظف ومكتبه والشاشة التي هو فيها والساعة،
    /// بلا أن يكتب شرحًا. نص واحد يُبنى هنا كي يُختبر ولا يتبدّل بين الشاشات.
    /// </summary>
    public static string QuickHelpProblem(string actorName, string? officeName, string? screen, DateTime atUtc)
    {
        var where = string.IsNullOrWhiteSpace(screen) ? "شاشة غير معروفة" : screen!.Trim();
        return "طلب مساعدة سريع — " + (string.IsNullOrWhiteSpace(actorName) ? "موظف" : actorName.Trim())
            + (string.IsNullOrWhiteSpace(officeName) ? "" : " · مكتب " + officeName!.Trim())
            + " · " + where + " · " + Fmt.DateTime12(atUtc);
    }

    public async Task<(bool Ok, string Message)> CreateAsync(Actor actor, int? tripId, string? passengerName,
        string? problem, string? phone, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (actor.OfficeId is not int office) return (false, "لا مكتب لهذا المستخدم.");
        var text = (problem ?? string.Empty).Trim();
        if (text.Length < 5) return (false, "اكتب وصف المشكلة (٥ أحرف على الأقل).");
        if (text.Length > 1000) return (false, "الوصف طويل — ١٠٠٠ حرف كحد أقصى.");
        Trip? trip = null;
        if (tripId is int tid) trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tid, ct);
        var officeName = await _db.Offices.AsNoTracking().Where(o => o.Id == office).Select(o => o.Name).FirstOrDefaultAsync(ct);
        var req = new SupportRequest
        {
            OfficeId = office, OfficeName = officeName, TripId = trip?.Id, TripCode = trip?.Code,
            PassengerName = string.IsNullOrWhiteSpace(passengerName) ? null : passengerName!.Trim(),
            Problem = text, Phone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim(),
            Status = "open", AtUtc = _clock.UtcNow, ByUserId = actor.UserId, ByName = actor.UserName
        };
        _db.SupportRequests.Add(req);
        await _db.SaveChangesAsync(ct);
        await new NotificationService(_db, _clock).RaiseAsync("support",
            $"طلب دعم من {officeName}",
            (trip is null ? "بلا رحلة" : $"رحلة {trip.Code}") + (req.PassengerName is null ? "" : $" · راكب {req.PassengerName}") + $" · {text}",
            null, ct);
        _audit.Log(actor, "طلب دعم", "SupportRequest", req.Id.ToString(),
            $"{officeName} — {(trip is null ? "بلا رحلة" : "رحلة " + trip.Code)} — {text}");
        await _db.SaveChangesAsync(ct);
        return (true, "أُرسل طلب الدعم للمكتب الرئيسي.");
    }

    public sealed record Row(int Id, string OfficeName, string? TripCode, string? Passenger, string? Phone,
        string? Problem, string Status, DateTime AtUtc, string? ByName, string? Answer, DateTime? AnsweredAtUtc);

    public async Task<IReadOnlyList<Row>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.SupportRequests.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int office) q = q.Where(r => r.OfficeId == office);
        var rows = await q.OrderByDescending(r => r.Id).Take(200).ToListAsync(ct);
        return rows.Select(r => new Row(r.Id, r.OfficeName ?? "—", r.TripCode, r.PassengerName, r.Phone,
            r.Problem, r.Status, r.AtUtc, r.ByName, r.Answer, r.AnsweredAtUtc)).ToList();
    }

    public async Task<(bool Ok, string Message)> AnswerAsync(Actor actor, int id, string? answer, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var r = await _db.SupportRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return (false, "الطلب غير موجود.");
        if (r.Status == "closed") return (false, "الطلب مغلق.");
        if (string.IsNullOrWhiteSpace(answer)) return (false, "نص الرد مطلوب.");
        if (!actor.SeesAllOffices) return (false, "الرد من الإدارة (المالك أو المدير).");
        r.Answer = answer.Trim();
        r.AnsweredAtUtc = _clock.UtcNow;
        r.AnsweredByName = actor.UserName;
        r.Status = "answered";
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "رد على طلب دعم", "SupportRequest", r.Id.ToString(), answer.Trim());
        await _db.SaveChangesAsync(ct);
        return (true, "سُجّل الرد.");
    }

    public async Task<(bool Ok, string Message)> CloseAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var r = await _db.SupportRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return (false, "الطلب غير موجود.");
        if (r.Status == "closed") return (false, "الطلب مغلق بالفعل.");
        if (!actor.SeesAllOffices && actor.OfficeId != r.OfficeId) return (false, "الإغلاق من الإدارة أو مكتب الطلب.");
        r.Status = "closed";
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إغلاق طلب دعم", "SupportRequest", r.Id.ToString(), "إغلاق بحالة بلا حذف");
        await _db.SaveChangesAsync(ct);
        return (true, "أُغلق الطلب (بلا حذف).");
    }
}
