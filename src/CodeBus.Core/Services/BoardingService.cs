using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٦٣: الصعود بالمسح من الموبايل — المشرف يمسح كود التذكرة فيرى الراكب والمقعد والرحلة،
/// ثم يؤكّد الصعود. لا حذف: الرجوع عن الصعود قيد عكسي بسبب محفوظ. ولا صعود مرتين لنفس التذكرة.
/// </summary>
public sealed class BoardingService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public BoardingService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public sealed record Found(int TicketId, string TicketNumber, string Passenger, int SeatNumber,
        string TripCode, string LineName, DateTime DepartureAtUtc, string Status, bool Boarded,
        DateTime? BoardedAtUtc, string? BoardedBy);

    /// <summary>يبحث بكود التذكرة كما هو مطبوع عليها (نفس رمز QR).</summary>
    public async Task<Found?> FindAsync(string? code, CancellationToken ct = default)
    {
        var c = (code ?? string.Empty).Trim();
        if (c.Length == 0) return null;
        var t = await _db.Tickets.AsNoTracking()
            .Where(x => x.TicketNumber == c || ("T-" + x.Id.ToString()) == c || x.TicketNumber == "T-" + c)
            .Select(x => new
            {
                x.Id, x.TicketNumber, x.PassengerName, x.SeatNumber, x.Status,
                x.BoardedAtUtc, x.BoardedBy,
                TripCode = x.Trip != null ? x.Trip.Code : "",
                LineName = x.Trip != null ? x.Trip.LineName : "",
                Departure = x.Trip != null ? x.Trip.DepartureAtUtc : DateTime.MinValue
            })
            .FirstOrDefaultAsync(ct);
        if (t is null) return null;
        return new Found(t.Id, t.TicketNumber, t.PassengerName, t.SeatNumber, t.TripCode, t.LineName,
            t.Departure, t.Status.ToString(), t.BoardedAtUtc is not null, t.BoardedAtUtc, t.BoardedBy);
    }

    /// <summary>يؤكّد الصعود. يرفض الملغاة، ويرفض الصعود مرتين.</summary>
    public async Task<(bool Ok, string Message)> BoardAsync(int ticketId, string actor, CancellationToken ct = default)
    {
        var t = await _db.Tickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return (false, "التذكرة غير موجودة.");
        if (t.Status == TicketStatus.Cancelled) return (false, "التذكرة ملغاة — لا صعود لها.");
        if (t.BoardedAtUtc is not null && t.BoardUndoneAtUtc is null)
            return (false, $"سبق تأكيد صعودها في {Fmt.DateTime12(t.BoardedAtUtc.Value)} بواسطة {t.BoardedBy}.");
        t.BoardedAtUtc = _clock.UtcNow;
        t.BoardedBy = actor;
        t.BoardUndoneAtUtc = null;
        t.BoardUndoneReason = null;
        await _db.SaveChangesAsync(ct);
        return (true, $"تم صعود {t.PassengerName} — مقعد {t.SeatNumber}.");
    }

    /// <summary>الرجوع عن الصعود: قيد عكسي بسبب محفوظ — التذكرة تبقى ولا تُحذف.</summary>
    public async Task<(bool Ok, string Message)> UndoAsync(int ticketId, string reason, string actor, CancellationToken ct = default)
    {
        var t = await _db.Tickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return (false, "التذكرة غير موجودة.");
        if (t.BoardedAtUtc is null || t.BoardUndoneAtUtc is not null) return (false, "لا صعود قائم لهذه التذكرة.");
        if (string.IsNullOrWhiteSpace(reason)) return (false, "سبب الرجوع مطلوب.");
        t.BoardUndoneAtUtc = _clock.UtcNow;
        t.BoardUndoneReason = $"{reason.Trim()} — {actor}";
        await _db.SaveChangesAsync(ct);
        return (true, "رُجع الصعود وسُجّل السبب. التذكرة باقية كما هي.");
    }

    /// <summary>آخر من صعد على رحلة التذكرة — ليتحقق المشرف من العدد أمامه.</summary>
    public async Task<List<(string Passenger, int Seat, DateTime AtUtc)>> RecentAsync(int ticketId, CancellationToken ct = default)
    {
        var tripId = await _db.Tickets.AsNoTracking().Where(t => t.Id == ticketId).Select(t => t.TripId).FirstOrDefaultAsync(ct);
        var rows = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.BoardedAtUtc != null && t.BoardUndoneAtUtc == null)
            .OrderByDescending(t => t.BoardedAtUtc)
            .Select(t => new { t.PassengerName, t.SeatNumber, At = t.BoardedAtUtc!.Value })
            .Take(20).ToListAsync(ct);
        return rows.Select(r => (r.PassengerName, r.SeatNumber, r.At)).ToList();
    }
}
