using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تنبيه وصول الحافلة وتأخرها (أمر المالك ٢٦ ديسمبر — الفكرة ٤ من ست).
/// يصل لمكاتب الخط في الشاشة، ولا يمنع إقلاعًا ولا بيعًا، ولا حذف (الإلغاء بحالة).
/// عند ربط GPS لاحقًا يُقترح الوصول تلقائيًا من الموقع — الشاشة مهيّأة لذلك ولم يُوصَّل بعد.
/// </summary>
public sealed class TripNoticeService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public TripNoticeService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS TripNotices (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, TripId INTEGER NOT NULL DEFAULT 0, TripCode TEXT NULL,
  LineName TEXT NULL, OfficeId INTEGER NOT NULL DEFAULT 0, OfficeName TEXT NULL, Kind TEXT NOT NULL DEFAULT 'arrived',
  DelayMinutes INTEGER NOT NULL DEFAULT 0, Note TEXT NULL, AtUtc TEXT NOT NULL, ByUserId INTEGER NOT NULL DEFAULT 0,
  ByName TEXT NULL, Status TEXT NOT NULL DEFAULT 'live');", ct);
        }
        catch { /* القاعدة الحيّة تُنشئها في DatabaseInitializer */ }
    }

    public async Task<(bool Ok, string Message)> RaiseAsync(Actor actor, int tripId, string? kind, int delayMinutes,
        string? note, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return (false, "الرحلة غير موجودة.");
        if (trip.Status == TripStatus.Cancelled) return (false, "الرحلة ملغاة.");
        var k = kind == "delayed" ? "delayed" : "arrived";
        if (k == "delayed" && (delayMinutes < 1 || delayMinutes > 600)) return (false, "مدة التأخير بالدقائق من ١ إلى ٦٠٠.");
        var officeName = await _db.Offices.AsNoTracking().Where(o => o.Id == trip.OfficeId).Select(o => o.Name).FirstOrDefaultAsync(ct);
        var notice = new TripNotice
        {
            TripId = trip.Id, TripCode = trip.Code, LineName = trip.LineName, OfficeId = trip.OfficeId,
            OfficeName = officeName, Kind = k, DelayMinutes = k == "delayed" ? delayMinutes : 0,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            AtUtc = _clock.UtcNow, ByUserId = actor.UserId, ByName = actor.UserName, Status = "live"
        };
        _db.TripNotices.Add(notice);
        await _db.SaveChangesAsync(ct);
        await new NotificationService(_db, _clock).RaiseAsync("trip_notice",
            $"{(k == "delayed" ? "تأخر" : "وصول")} — رحلة {trip.Code}",
            $"{(k == "delayed" ? $"تأخرت {delayMinutes} دقيقة" : "الحافلة وصلت")} · {trip.LineName} · أبلغ {actor.UserName}"
            + (notice.Note is null ? "" : $" · {notice.Note}"), trip.OfficeId, ct);
        _audit.Log(actor, k == "delayed" ? "تنبيه تأخر حافلة" : "تنبيه وصول حافلة", "TripNotice", notice.Id.ToString(),
            $"رحلة {trip.Code} — {(k == "delayed" ? $"تأخر {delayMinutes} دقيقة" : "وصلت")}" + (notice.Note is null ? "" : $" — {notice.Note}"));
        await _db.SaveChangesAsync(ct);
        // البند ١٠: تسجيل التأخر يُحضِّر آليًا إشعارًا لكل راكب على الرحلة (لا يُرسل من نفسه).
        if (k == "delayed")
        {
            try { await new PassengerDelayService(_db, _clock, _audit).PrepareAsync(actor, trip.Id, delayMinutes, note, ct); }
            catch { /* لا يُفشل تنبيه المكتب بسبب تحضير إشعار الركاب */ }
        }
        return (true, k == "delayed" ? "أُرسل تنبيه التأخر لمكاتب الخط." : "أُرسل تنبيه الوصول لمكاتب الخط.");
    }

    public sealed record Row(int Id, string TripCode, string LineName, string OfficeName, string Kind, int DelayMinutes,
        string? Note, DateTime AtUtc, string? ByName, string Status);

    public async Task<IReadOnlyList<Row>> RecentAsync(Actor actor, int take = 100, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.TripNotices.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int office) q = q.Where(n => n.OfficeId == office);
        var rows = await q.OrderByDescending(n => n.Id).Take(take).ToListAsync(ct);
        return rows.Select(n => new Row(n.Id, n.TripCode ?? "—", n.LineName ?? "—", n.OfficeName ?? "—", n.Kind,
            n.DelayMinutes, n.Note, n.AtUtc, n.ByName, n.Status)).ToList();
    }

    /// <summary>إلغاء بحالة لا بحذف.</summary>
    public async Task<(bool Ok, string Message)> CancelAsync(Actor actor, int id, string? reason, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var n = await _db.TripNotices.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null) return (false, "التنبيه غير موجود.");
        if (n.Status == "canceled") return (false, "التنبيه ملغى بالفعل.");
        if (!actor.SeesAllOffices && actor.OfficeId != n.OfficeId) return (false, "لا تلغي تنبيه مكتب آخر.");
        if (string.IsNullOrWhiteSpace(reason)) return (false, "سبب الإلغاء مطلوب.");
        n.Status = "canceled";
        n.Note = (n.Note is null ? "" : n.Note + " · ") + "أُلغي: " + reason!.Trim() + " — " + actor.UserName;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء تنبيه حافلة", "TripNotice", n.Id.ToString(), reason.Trim());
        await _db.SaveChangesAsync(ct);
        return (true, "أُلغي التنبيه (بلا حذف).");
    }
}
