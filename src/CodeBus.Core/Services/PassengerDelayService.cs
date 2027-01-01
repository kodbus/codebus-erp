using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// إشعار الركاب بتأخر الرحلة آليًا (البند ١٠ من قائمة المالك).
/// عند تسجيل تأخر الرحلة (تنبيه «تأخرت») تُحضَّر رسالة لكل راكب على التذكرة: اسمه ومقعده
/// وعدد دقائق التأخير، مع نص جاهز لواتساب. التحضير آلي، والإرسال يبقى بيد الموظف
/// (لا يُرسل البرنامج رسالة من نفسه إلى رقم راكب). لا حذف: كل سطر يُثبت وقت إبلاغه.
/// </summary>
public sealed class PassengerDelayService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PassengerDelayService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PassengerDelayNotices (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  TripId INTEGER NOT NULL DEFAULT 0,
  TripCode TEXT NULL,
  LineName TEXT NULL,
  TicketId INTEGER NOT NULL DEFAULT 0,
  SeatNumber INTEGER NOT NULL DEFAULT 0,
  PassengerName TEXT NULL,
  Phone TEXT NULL,
  DelayMinutes INTEGER NOT NULL DEFAULT 0,
  Message TEXT NULL,
  AtUtc TEXT NOT NULL,
  NotifiedAtUtc TEXT NULL,
  NotifiedByName TEXT NULL,
  ByUserId INTEGER NOT NULL DEFAULT 0,
  ByName TEXT NULL);", ct);
        }
        catch { /* القاعدة الحيّة تُنشئها في DatabaseInitializer */ }
    }

    /// <summary>نص الرسالة لراكب واحد — بلا مبلغ ولا بيانات داخلية.</summary>
    public static string BuildMessage(string tripCode, string? lineName, int delayMinutes, int seat, string? reason)
    {
        var head = $"عزيزي الراكب، نعتذر: رحلة {tripCode}";
        if (!string.IsNullOrWhiteSpace(lineName)) head += $" ({lineName})";
        head += $" متأخرة عن موعدها بنحو {delayMinutes} دقيقة";
        if (!string.IsNullOrWhiteSpace(reason)) head += $" — {reason!.Trim()}";
        return head + $". مقعدك رقم {seat}. شكرًا لتفهّمك — كود باص";
    }

    /// <summary>
    /// يُحضّر إشعارًا لكل راكب على تذكرة سارية في الرحلة. لا يكرر: نفس الرحلة ونفس الراكب
    /// ونفس عدد الدقائق لا تُنشئ سطرًا ثانيًا. يعيد عدد الإشعارات المحضَّرة الآن.
    /// </summary>
    public async Task<(bool Ok, string Message, int Prepared)> PrepareAsync(Actor actor, int tripId, int delayMinutes,
        string? reason, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (delayMinutes < 1 || delayMinutes > 600) return (false, "مدة التأخير بالدقائق من ١ إلى ٦٠٠.", 0);
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return (false, "الرحلة غير موجودة.", 0);
        if (!actor.CanAccessOffice(trip.OfficeId)) return (false, "الرحلة ليست في نطاق مكتبك.", 0);
        if (trip.Status == TripStatus.Cancelled) return (false, "الرحلة ملغاة — لا يُحضَّر لها إشعار تأخر.", 0);

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.Status == TicketStatus.Issued)
            .OrderBy(t => t.SeatNumber).ToListAsync(ct);
        if (tickets.Count == 0) return (true, "لا ركاب على هذه الرحلة — لا شيء يُحضَّر.", 0);

        var existing = await _db.PassengerDelayNotices.AsNoTracking()
            .Where(n => n.TripId == tripId && n.DelayMinutes == delayMinutes)
            .Select(n => n.TicketId).ToListAsync(ct);
        var have = existing.ToHashSet();
        var added = 0;
        foreach (var t in tickets)
        {
            if (have.Contains(t.Id)) continue;
            _db.PassengerDelayNotices.Add(new PassengerDelayNotice
            {
                TripId = trip.Id, TripCode = trip.Code, LineName = trip.LineName, TicketId = t.Id,
                SeatNumber = t.SeatNumber, PassengerName = t.PassengerName, Phone = t.PassengerPhone,
                DelayMinutes = delayMinutes,
                Message = BuildMessage(trip.Code, trip.LineName, delayMinutes, t.SeatNumber, reason),
                AtUtc = _clock.UtcNow, ByUserId = actor.UserId, ByName = actor.UserName
            });
            added++;
        }
        if (added > 0)
        {
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "تحضير إشعار تأخر للركاب", "Trip", tripId.ToString(),
                $"رحلة {trip.Code} — تأخر {delayMinutes} دقيقة — {added} راكب");
            await _db.SaveChangesAsync(ct);
        }
        return (true, added > 0 ? $"حُضِّر إشعار لـ {added} راكب." : "كل ركاب الرحلة لهم إشعار بهذه المدة بالفعل.", added);
    }

    public sealed record Row(int Id, int TripId, string TripCode, string LineName, int Seat, string PassengerName,
        string? Phone, int DelayMinutes, string Message, DateTime AtUtc, DateTime? NotifiedAtUtc, string? NotifiedByName);

    public async Task<IReadOnlyList<Row>> ForTripAsync(int tripId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var rows = await _db.PassengerDelayNotices.AsNoTracking()
            .Where(n => n.TripId == tripId).OrderBy(n => n.SeatNumber).ToListAsync(ct);
        return rows.Select(n => new Row(n.Id, n.TripId, n.TripCode ?? "—", n.LineName ?? "—", n.SeatNumber,
            n.PassengerName ?? "—", n.Phone, n.DelayMinutes, n.Message ?? "", n.AtUtc, n.NotifiedAtUtc, n.NotifiedByName)).ToList();
    }

    /// <summary>يسجّل أن الموظف أبلغ الراكب (لا يرسل شيئًا بنفسه).</summary>
    public async Task<(bool Ok, string Message)> MarkNotifiedAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var n = await _db.PassengerDelayNotices.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null) return (false, "الإشعار غير موجود.");
        if (n.NotifiedAtUtc is not null) return (false, "مسجَّل كإبلاغ سابق.");
        n.NotifiedAtUtc = _clock.UtcNow;
        n.NotifiedByName = actor.UserName;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إبلاغ راكب بتأخر الرحلة", "PassengerDelayNotice", n.Id.ToString(),
            $"رحلة {n.TripCode} — مقعد {n.SeatNumber} — {n.PassengerName}");
        await _db.SaveChangesAsync(ct);
        return (true, "سُجّل إبلاغ الراكب.");
    }
}
