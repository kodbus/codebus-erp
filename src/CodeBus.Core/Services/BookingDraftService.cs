using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// مسودات الحجز: لكل موظف مسوداته وحدها، بلا تذكرة وبلا أثر مالي، وتنتهي بعد ٢٤ ساعة.
/// </summary>
public class BookingDraftService
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private const int MaxPerUser = 10;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public BookingDraftService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>مسودات المستخدم الحيّة (غير المنتهية) — لغيره لا شيء إطلاقًا.</summary>
    public async Task<List<BookingDraft>> MineAsync(Actor actor, int? tripId = null, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var q = _db.BookingDrafts.AsNoTracking().Where(d => d.UserId == actor.UserId && d.ExpiresAtUtc > now);
        if (tripId is not null) q = q.Where(d => d.TripId == tripId);
        return await q.OrderByDescending(d => d.SavedAtUtc).Take(MaxPerUser).ToListAsync(ct);
    }

    public async Task<OperationResult<BookingDraft>> SaveAsync(Actor actor, int tripId, string? passengerName, string? phone,
        string? seats, decimal? paid, string? note, CancellationToken ct = default)
    {
        if (tripId <= 0) return OperationResult<BookingDraft>.Fail("اختر الرحلة أولًا.", "no_trip");
        if (string.IsNullOrWhiteSpace(passengerName) && string.IsNullOrWhiteSpace(phone) && string.IsNullOrWhiteSpace(seats))
            return OperationResult<BookingDraft>.Fail("لا شيء يُحفظ — اكتب اسم الراكب أو الموبايل أو المقعد.", "empty");
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<BookingDraft>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult<BookingDraft>.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");

        await PurgeExpiredAsync(ct);

        // مسودة واحدة لكل (موظف، رحلة): الحفظ يحدّثها بدل تكديس نسخ.
        var row = await _db.BookingDrafts.FirstOrDefaultAsync(d => d.UserId == actor.UserId && d.TripId == tripId, ct);
        if (row is null)
        {
            row = new BookingDraft { UserId = actor.UserId, TripId = tripId };
            _db.BookingDrafts.Add(row);
        }
        row.PassengerName = (passengerName ?? "").Trim();
        row.PassengerPhone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        row.Seats = string.IsNullOrWhiteSpace(seats) ? null : seats.Trim();
        row.Paid = paid;
        row.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        row.SavedAtUtc = _clock.UtcNow;
        row.ExpiresAtUtc = _clock.UtcNow.Add(Lifetime);
        await _db.SaveChangesAsync(ct);
        return OperationResult<BookingDraft>.Ok(row);
    }

    public async Task<OperationResult> DeleteAsync(Actor actor, int id, CancellationToken ct = default)
    {
        var row = await _db.BookingDrafts.FirstOrDefaultAsync(d => d.Id == id && d.UserId == actor.UserId, ct);
        if (row is null) return OperationResult.Fail("المسودة غير موجودة أو ليست لك.", "not_found");
        _db.BookingDrafts.Remove(row);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>حذف المنتهية — يعمل مع كل حفظ وعند الفتح. لا يحذف مسودة حيّة.</summary>
    public async Task<int> PurgeExpiredAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        return await _db.BookingDrafts.Where(d => d.ExpiresAtUtc <= now).ExecuteDeleteAsync(ct);
    }
}
