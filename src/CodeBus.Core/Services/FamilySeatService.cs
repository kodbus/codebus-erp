using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// مقاعد العائلات/النساء (أمر المالك ٢٥ ديسمبر): خيار **مطفأ افتراضيًا** على كل رحلة،
/// لا يعمل إلا بتفعيل المالك. عند التفعيل تُحجز أرقام مقاعد محددة، ولا تُباع إلا بتأشيرة
/// «عائلة/سيدة» على التذكرة. وإطفاؤه يعيد المقاعد للبيع العادي فورًا (بلا حذف أي تذكرة صدرت).
/// </summary>
public sealed class FamilySeatService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public FamilySeatService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    public static IReadOnlyList<int> Parse(string? csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x.Trim(), out var n) ? n : 0).Where(n => n > 0).Distinct().OrderBy(n => n).ToList();

    public static bool IsFamilySeat(Trip trip, int seat) =>
        trip.FamilySeatsEnabled && Parse(trip.FamilySeats).Contains(seat);

    /// <summary>تفعيل/إطفاء الخيار وتحديد المقاعد — بصلاحية إدارة الرحلات، ومع سطر تدقيق.</summary>
    public async Task<OperationResult<string>> SetAsync(Actor actor, int tripId, bool enabled, string? seatsCsv, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult<string>.Fail("تعديل الرحلة من صلاحية المالك أو المدير.", "forbidden");
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<string>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId))
            return OperationResult<string>.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");

        var seats = Parse(seatsCsv);
        if (enabled && seats.Count == 0)
            return OperationResult<string>.Fail("اختر مقعدًا واحدًا على الأقل لتفعيل خيار العائلات.", "seats_required");
        var over = seats.Where(s => s < 1 || s > trip.SeatCapacity).ToList();
        if (over.Count > 0)
            return OperationResult<string>.Fail(
                $"المقاعد {string.Join("، ", over)} خارج سعة الحافلة ({trip.SeatCapacity}).", "seat_out_of_range");

        // المقعد المباع بالفعل لا يُحجز للعائلات — التذاكر الصادرة لا تُمسّ.
        if (enabled && seats.Count > 0)
        {
            var sold = await _db.SeatAllocations.AsNoTracking()
                .Where(a => a.TripId == trip.Id && seats.Contains(a.SeatNumber))
                .Select(a => a.SeatNumber).ToListAsync(ct);
            if (sold.Count > 0)
                return OperationResult<string>.Fail(
                    $"المقاعد {string.Join("، ", sold)} مباعة بالفعل ولا يمكن حجزها للعائلات.", "seat_sold");
        }

        var before = trip.FamilySeatsEnabled ? $"مفعّل ({string.Join("، ", Parse(trip.FamilySeats))})" : "مطفأ";
        trip.FamilySeatsEnabled = enabled;
        trip.FamilySeats = enabled ? string.Join(",", seats) : null;
        await _db.SaveChangesAsync(ct);
        var after = enabled ? $"مفعّل ({string.Join("، ", seats)})" : "مطفأ";
        _audit.Log(actor, "تعديل مقاعد العائلات", "Trip", trip.Id.ToString(),
            $"{trip.Code} — {trip.LineName}: {before} ⇒ {after}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(after);
    }
}
