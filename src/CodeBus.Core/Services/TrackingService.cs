using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تتبّع الحافلة: السائق يشارك موقع هاتفه لرحلة، ويُحفظ آخر موقع واحد لكل رحلة.
/// الموقع من هاتف السائق لا من جهاز في الحافلة، ويُعلَن قديمًا بعد خمس دقائق بلا تحديث.
/// </summary>
public class TrackingService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public TrackingService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>
    /// أمر المالك ٣٠ ديسمبر: اسم سائق الرحلة كما هو مسجَّل لعرضه في بطاقة الباص على صفحة التتبع.
    /// بلا سائق على الرحلة ⇒ «بلا سائق مسجَّل». لا اسم مخترع.
    /// </summary>
    public const string NoDriverLabel = "بلا سائق مسجَّل";

    public async Task<string> TripDriverNameAsync(int? driverId, CancellationToken ct = default)
    {
        if (driverId is not int id) return NoDriverLabel;
        var name = await _db.Drivers.AsNoTracking().Where(d => d.Id == id).Select(d => d.FullName).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(name) ? NoDriverLabel : name!.Trim();
    }


    public async Task<OperationResult<TripLocation>> ShareAsync(Actor actor, ShareLocationRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ViewTrips))
            return OperationResult<TripLocation>.Fail("مشاركة الموقع من صلاحية مستخدمي الرحلات.", "forbidden");
        if (request.Latitude is < -90 or > 90 || request.Longitude is < -180 or > 180)
            return OperationResult<TripLocation>.Fail("إحداثيات الموقع غير صحيحة.", "invalid_coordinates");

        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.TripId, ct);
        if (trip is null) return OperationResult<TripLocation>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult<TripLocation>.Fail("هذه الرحلة تتبع مكتبًا آخر.", "forbidden");

        var row = await _db.TripLocations.FirstOrDefaultAsync(l => l.TripId == request.TripId, ct);
        if (row is null)
        {
            row = new TripLocation { TripId = trip.Id, OfficeId = trip.OfficeId };
            _db.TripLocations.Add(row);
        }

        row.OfficeId = trip.OfficeId;
        row.Latitude = request.Latitude;
        row.Longitude = request.Longitude;
        row.AccuracyMeters = request.AccuracyMeters;
        row.UpdatedAtUtc = _clock.UtcNow;
        row.IsSharing = true;
        row.StoppedAtUtc = null;
        row.UserId = actor.UserId;

        await _db.SaveChangesAsync(ct);
        return OperationResult<TripLocation>.Ok(row);
    }

    public async Task<OperationResult<TripLocation>> StopAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ViewTrips))
            return OperationResult<TripLocation>.Fail("إيقاف المشاركة من صلاحية مستخدمي الرحلات.", "forbidden");

        var row = await _db.TripLocations.FirstOrDefaultAsync(l => l.TripId == tripId, ct);
        if (row is null) return OperationResult<TripLocation>.Fail("لا توجد مشاركة لهذه الرحلة.", "not_found");
        if (!actor.CanAccessOffice(row.OfficeId)) return OperationResult<TripLocation>.Fail("هذه الرحلة تتبع مكتبًا آخر.", "forbidden");

        row.IsSharing = false;
        row.StoppedAtUtc = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        return OperationResult<TripLocation>.Ok(row);
    }

    public async Task<TripLocation?> GetAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var row = await _db.TripLocations.AsNoTracking().FirstOrDefaultAsync(l => l.TripId == tripId, ct);
        if (row is null) return null;
        if (!actor.CanAccessOffice(row.OfficeId)) return null;
        return row;
    }

    /// <summary>حالة المشاركة كما تُعرض: لم تبدأ / تعمل / قديم / متوقفة.</summary>
    public string StateOf(TripLocation? row)
    {
        if (row is null) return "none";
        if (!row.IsSharing) return "stopped";
        return _clock.UtcNow - row.UpdatedAtUtc > TripLocation.StaleAfter ? "stale" : "live";
    }
}
