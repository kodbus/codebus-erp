using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// قائمة انتظار المقاعد (قرار المالك ٢٥ ديسمبر): تسجيل راكب على رحلة، بالترتيب، بلا حذف.
/// أول مقعد يُتحرِّر يُعرض على أول واحد في القائمة، ثم يُحوَّل إلى تذكرة أو يُلغى بسبب مسجّل.
/// </summary>
public sealed class SeatWaitlistService
{
    public const string Waiting = "waiting";
    public const string Offered = "offered";
    public const string Converted = "converted";
    public const string Cancelled = "cancelled";

    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public SeatWaitlistService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public async Task<IReadOnlyList<SeatWaitlist>> ListAsync(int tripId, CancellationToken ct = default)
        => await _db.SeatWaitlists.AsNoTracking()
            .Where(w => w.TripId == tripId)
            .OrderBy(w => w.Status == Cancelled || w.Status == Converted ? 1 : 0)
            .ThenBy(w => w.CreatedAtUtc).ThenBy(w => w.Id)
            .ToListAsync(ct);

    public async Task<int> WaitingCountAsync(int tripId, CancellationToken ct = default)
        => await _db.SeatWaitlists.AsNoTracking().CountAsync(w => w.TripId == tripId && (w.Status == Waiting || w.Status == Offered), ct);

    public async Task<OperationResult<SeatWaitlist>> AddAsync(Actor actor, int tripId, string? name, string? phone,
        int seats, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<SeatWaitlist>.Fail("ليس لديك صلاحية تسجيل قائمة الانتظار.", "forbidden");
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<SeatWaitlist>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId))
            return OperationResult<SeatWaitlist>.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden_office");
        if (trip.Status != TripStatus.Scheduled)
            return OperationResult<SeatWaitlist>.Fail("الرحلة ليست مجدولة — لا قائمة انتظار عليها.", "trip_closed");
        if (trip.DepartureAtUtc <= _clock.UtcNow)
            return OperationResult<SeatWaitlist>.Fail("الرحلة انطلق موعدها — لا قائمة انتظار عليها.", "trip_departed");

        var n = (name ?? string.Empty).Trim();
        if (n.Length < 3) return OperationResult<SeatWaitlist>.Fail("اسم الراكب مطلوب.", "invalid_name");
        var p = new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (p.Length < 8) return OperationResult<SeatWaitlist>.Fail("رقم هاتف الراكب مطلوب.", "invalid_phone");
        if (seats < 1 || seats > 10) return OperationResult<SeatWaitlist>.Fail("عدد المقاعد من ١ إلى ١٠.", "invalid_seats");

        var duplicate = await _db.SeatWaitlists.AsNoTracking().FirstOrDefaultAsync(w =>
            w.TripId == tripId && w.PassengerPhone == p && (w.Status == Waiting || w.Status == Offered), ct);
        if (duplicate is not null)
            return OperationResult<SeatWaitlist>.Fail("هذا الرقم مسجّل بالفعل في قائمة هذه الرحلة.", "duplicate");

        var row = new SeatWaitlist
        {
            TripId = tripId,
            OfficeId = trip.OfficeId,
            PassengerName = n,
            PassengerPhone = p,
            Seats = seats,
            Status = Waiting,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedByUserId = actor.UserId,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.SeatWaitlists.Add(row);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "قائمة انتظار مقاعد", "Trip", tripId.ToString(), $"تسجيل {n} في قائمة الانتظار ({seats} مقعد)");
        await _db.SaveChangesAsync(ct);
        return OperationResult<SeatWaitlist>.Ok(row);
    }

    /// <summary>عرض أول مقعد متحرِّر على أول واحد في القائمة.</summary>
    public async Task<OperationResult<SeatWaitlist>> OfferAsync(Actor actor, int id, int seatNumber, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<SeatWaitlist>.Fail("ليس لديك صلاحية العرض على قائمة الانتظار.", "forbidden");
        var row = await _db.SeatWaitlists.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (row is null) return OperationResult<SeatWaitlist>.Fail("السطر غير موجود.", "not_found");
        if (!actor.CanAccessOffice(row.OfficeId))
            return OperationResult<SeatWaitlist>.Fail("هذا السطر يخص مكتبًا آخر.", "forbidden_office");
        if (row.Status != Waiting)
            return OperationResult<SeatWaitlist>.Fail("لا يمكن العرض على هذا السطر في حالته الحالية.", "invalid_status");
        if (seatNumber < 1)
            return OperationResult<SeatWaitlist>.Fail("رقم المقعد غير صحيح.", "invalid_seat");

        var taken = await _db.SeatAllocations.AsNoTracking()
            .AnyAsync(a => a.TripId == row.TripId && a.SeatNumber == seatNumber, ct);
        if (taken) return OperationResult<SeatWaitlist>.Fail("هذا المقعد مشغول الآن.", "seat_taken");

        row.Status = Offered;
        row.OfferedSeat = seatNumber;
        row.OfferedAtUtc = _clock.UtcNow;
        _audit.Log(actor, "عرض مقعد من قائمة الانتظار", "SeatWaitlist", row.Id.ToString(),
            $"{row.PassengerName} — المقعد {seatNumber} على الرحلة {row.TripId}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<SeatWaitlist>.Ok(row);
    }

    /// <summary>ربط السطر بتذكرة صدرت له (تحويل) — يُغلق السطر بلا حذف.</summary>
    public async Task<OperationResult<SeatWaitlist>> ConvertAsync(Actor actor, int id, int ticketId, CancellationToken ct = default)
    {
        var row = await _db.SeatWaitlists.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (row is null) return OperationResult<SeatWaitlist>.Fail("السطر غير موجود.", "not_found");
        if (!actor.CanAccessOffice(row.OfficeId))
            return OperationResult<SeatWaitlist>.Fail("هذا السطر يخص مكتبًا آخر.", "forbidden_office");
        if (row.Status is Converted or Cancelled)
            return OperationResult<SeatWaitlist>.Fail("السطر مغلق بالفعل.", "invalid_status");
        row.Status = Converted;
        row.TicketId = ticketId;
        row.ClosedAtUtc = _clock.UtcNow;
        row.CloseReason = "صدرت تذكرة";
        _audit.Log(actor, "تحويل قائمة انتظار إلى تذكرة", "SeatWaitlist", row.Id.ToString(), $"تذكرة {ticketId}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<SeatWaitlist>.Ok(row);
    }

    /// <summary>إلغاء السطر — يُبقى في السجل مع السبب (لا حذف).</summary>
    public async Task<OperationResult<SeatWaitlist>> CancelAsync(Actor actor, int id, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<SeatWaitlist>.Fail("ليس لديك صلاحية إلغاء سطر الانتظار.", "forbidden");
        var row = await _db.SeatWaitlists.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (row is null) return OperationResult<SeatWaitlist>.Fail("السطر غير موجود.", "not_found");
        if (!actor.CanAccessOffice(row.OfficeId))
            return OperationResult<SeatWaitlist>.Fail("هذا السطر يخص مكتبًا آخر.", "forbidden_office");
        if (row.Status is Converted or Cancelled)
            return OperationResult<SeatWaitlist>.Fail("السطر مغلق بالفعل.", "invalid_status");
        row.Status = Cancelled;
        row.ClosedAtUtc = _clock.UtcNow;
        row.CloseReason = string.IsNullOrWhiteSpace(reason) ? "إلغاء" : reason!.Trim();
        _audit.Log(actor, "إلغاء سطر قائمة انتظار", "SeatWaitlist", row.Id.ToString(), row.CloseReason);
        await _db.SaveChangesAsync(ct);
        return OperationResult<SeatWaitlist>.Ok(row);
    }
}
