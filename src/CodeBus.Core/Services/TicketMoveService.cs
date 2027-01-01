using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تغيير موعد الرحلة (قرار المالك ٢٥ ديسمبر): ينقل الراكب تذكرته إلى رحلة أخرى **على نفس الخط**،
/// بنفس السعر أو بفرق يُحصَّل في المكتب، ويُحرَّر مقعده القديم في نفس اللحظة —
/// بلا إلغاء وبلا إعادة شراء، وبلا مقعد مزدوج. لا يُنقل إلى خط آخر ولا إلى رحلة منتهية أو ملغاة.
/// </summary>
public sealed class TicketMoveService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public TicketMoveService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public sealed record MoveResult(string OldNumber, string NewNumber, int OldSeat, int NewSeat,
        decimal PaidTransferred, decimal Collected, decimal NewPrice, string NewTripLine, DateTime NewDepartureUtc);

    /// <summary>الرحلات المتاحة لنقل تذكرة معيّنة: نفس الخط، مجدولة، لم تنطلق بعد.</summary>
    public async Task<IReadOnlyList<Trip>> CandidatesAsync(int ticketId, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return Array.Empty<Trip>();
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        if (trip is null) return Array.Empty<Trip>();
        var now = _clock.UtcNow;
        return await _db.Trips.AsNoTracking()
            .Where(t => t.Id != trip.Id && t.LineName == trip.LineName && t.Status == TripStatus.Scheduled && t.DepartureAtUtc > now)
            .OrderBy(t => t.DepartureAtUtc).ToListAsync(ct);
    }

    public async Task<OperationResult<MoveResult>> MoveAsync(Actor actor, int ticketId, int newTripId,
        CancellationToken ct = default, bool afterDeparture = false, string? guaranteeReason = null)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<MoveResult>.Fail("ليس لديك صلاحية تغيير موعد التذكرة.", "forbidden");
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<MoveResult>.Fail("التذكرة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(ticket.OfficeId))
            return OperationResult<MoveResult>.Fail("هذه التذكرة تخص مكتبًا آخر.", "forbidden_office");
        if (ticket.Status != TicketStatus.Issued)
            return OperationResult<MoveResult>.Fail("التذكرة ليست سارية — لا يُغيّر موعدها.", "not_issued");

        var oldTrip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        if (oldTrip is null) return OperationResult<MoveResult>.Fail("رحلة التذكرة غير موجودة.", "trip_not_found");
        // البند (نقل التذكرة): لا نقل بعد انطلاق رحلة التذكرة الحالية — إلا بضمان التحويلة.
        if (oldTrip.DepartureAtUtc <= _clock.UtcNow)
        {
            if (!afterDeparture)
                return OperationResult<MoveResult>.Fail("انطلقت رحلة التذكرة — لا يُنقل بعد الانطلاق.", "old_trip_departed");
            if ((guaranteeReason ?? "").Trim().Length < 3)
                return OperationResult<MoveResult>.Fail("ضمان التحويلة يحتاج سببًا مكتوبًا (لماذا لم يلحق الراكب).", "reason_required");
        }
        var newTrip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == newTripId, ct);
        if (newTrip is null) return OperationResult<MoveResult>.Fail("الرحلة الجديدة غير موجودة.", "new_trip_not_found");
        if (newTrip.Id == oldTrip.Id) return OperationResult<MoveResult>.Fail("التذكرة على هذه الرحلة بالفعل.", "same_trip");
        if (!string.Equals(newTrip.LineName, oldTrip.LineName, StringComparison.Ordinal))
            return OperationResult<MoveResult>.Fail($"النقل على نفس الخط فقط ({oldTrip.LineName}).", "different_line");
        if (newTrip.Status != TripStatus.Scheduled)
            return OperationResult<MoveResult>.Fail($"الرحلة الجديدة {newTrip.Status.Ar()} — لا يُنقل إليها.", "new_trip_closed");
        var now = _clock.UtcNow;
        if (newTrip.DepartureAtUtc <= now)
            return OperationResult<MoveResult>.Fail("الرحلة الجديدة انطلق موعدها — اختر رحلة قادمة.", "new_trip_departed");

        // المقعد: نفسه إن كان متاحًا، وإلا أول مقعد فارغ — ولا مقعد مزدوج.
        var taken = await _db.SeatAllocations.AsNoTracking().Where(a => a.TripId == newTrip.Id)
            .Select(a => a.SeatNumber).ToListAsync(ct);
        var seat = ticket.SeatNumber;
        if (taken.Contains(seat))
        {
            seat = Enumerable.Range(1, newTrip.SeatCapacity).FirstOrDefault(s => !taken.Contains(s));
            if (seat == 0) return OperationResult<MoveResult>.Fail("الرحلة الجديدة ممتلئة — لا مقعد متاح للنقل.", "new_trip_full");
        }

        // المال: المدفوع ينتقل كما هو، والفرق الموجب يُحصَّل في المكتب نقدًا ويُقيَّد على مكتب التذكرة.
        var newPrice = decimal.Round(newTrip.TicketPrice, 2);
        var paidBefore = decimal.Round(ticket.PaidAmount, 2);
        var dueOnNew = decimal.Round(newPrice - paidBefore, 2);
        // النقل إلى رحلة أرخص ممنوع الآن (لا استرداد فرق بلا قرار المالك).
        if (dueOnNew < -0.004m)
            return OperationResult<MoveResult>.Fail(
                $"الرحلة الجديدة أرخص بفارق {Math.Abs(dueOnNew):0.00} ج.م — لا يُنقل إلى رحلة أرخص حاليًا.", "cheaper_trip");
        var collect = dueOnNew > 0.004m ? dueOnNew : 0m;

        // تحرير المقعد القديم وحالة التذكرة القديمة (لا حذف).
        var oldAlloc = await _db.SeatAllocations.FirstOrDefaultAsync(a => a.TicketId == ticket.Id, ct);
        if (oldAlloc is not null) _db.SeatAllocations.Remove(oldAlloc);
        var moveReason = afterDeparture
            ? $"ضمان التحويلة (لم يلحق بالرحلة): {(guaranteeReason ?? "").Trim()} — إلى رحلة {newTrip.LineName} — {Fmt.DateTime12(newTrip.DepartureAtUtc)}"
            : $"تغيير موعد إلى رحلة {newTrip.LineName} — {Fmt.DateTime12(newTrip.DepartureAtUtc)}";
        var fromMove = ticket.Status;
        var wfMove = TicketWorkflow.Transition(ticket, TicketStatus.Cancelled, actor, now, moveReason);
        if (!wfMove.Succeeded) return OperationResult<MoveResult>.Fail(wfMove.Error!, wfMove.Code!);
        _audit.Log(actor, "حالة التذكرة", "Ticket", ticket.Id.ToString(),
            TicketWorkflow.AuditLine(ticket, fromMove, TicketStatus.Cancelled, actor, now, moveReason));

        var number = $"T-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var moved = new Ticket
        {
            TicketNumber = number,
            TripId = newTrip.Id,
            SeatNumber = seat,
            PassengerName = ticket.PassengerName,
            PassengerPhone = ticket.PassengerPhone,
            Price = newPrice,
            Discount = 0m,
            PaidAmount = paidBefore + collect,
            PaidCash = ticket.PaidCash + collect,
            PaidWallet = ticket.PaidWallet,
            PaidInsta = ticket.PaidInsta,
            PaidSub = ticket.PaidSub,
            PayMethod = ticket.PayMethod,
            Status = TicketStatus.Issued,
            IssuedAtUtc = now,
            IssuedByUserId = actor.UserId,
            OfficeId = ticket.OfficeId,
            Group = null,
            BoardStationId = ticket.BoardStationId,
            AlightStationId = ticket.AlightStationId,
            BagCount = ticket.BagCount,
            BagAmount = ticket.BagAmount,
            IsFemale = ticket.IsFemale,
            IsFree = ticket.IsFree,
            Note = $"نقل من تذكرة {ticket.TicketNumber} — تغيير موعد",
            PreviousDepartureAtUtc = oldTrip.DepartureAtUtc,
            ScheduleChangedAtUtc = now,
            ScheduleChangedBy = actor.UserName
        };
        _db.Tickets.Add(moved);
        await _db.SaveChangesAsync(ct);

        _db.SeatAllocations.Add(new SeatAllocation
        {
            TripId = newTrip.Id, SeatNumber = seat, TicketId = moved.Id, CreatedAtUtc = now,
            // جزء الخط ينتقل مع الراكب كما هو (أمر المالك ٣٠ ديسمبر).
            FromStationId = moved.BoardStationId, ToStationId = moved.AlightStationId
        });

        if (collect > 0m)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = LedgerDirection.In,
                Amount = collect,
                Method = "cash",
                Category = "فرق تغيير موعد",
                Description = $"فرق تغيير موعد تذكرة {ticket.TicketNumber} ← {number} — {newTrip.LineName}",
                TripId = newTrip.Id,
                TicketId = moved.Id,
                UserId = actor.UserId,
                ReferenceNumber = number,
                OfficeId = ticket.OfficeId
            });
        }
        _audit.Log(actor, "تغيير موعد تذكرة", "Ticket", moved.Id.ToString(),
            $"{ticket.TicketNumber} (كرسي {ticket.SeatNumber}) ← {number} (كرسي {seat}) · {newTrip.LineName} · " +
            $"السعر {Fmt.Money(newPrice)} · المحصّل قبله {Fmt.Money(paidBefore)} · فرق محصَّل {Fmt.Money(collect)}");

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OperationResult<MoveResult>.Ok(new MoveResult(ticket.TicketNumber, number, ticket.SeatNumber, seat,
            paidBefore, collect, newPrice, newTrip.LineName, newTrip.DepartureAtUtc));
    }
}
