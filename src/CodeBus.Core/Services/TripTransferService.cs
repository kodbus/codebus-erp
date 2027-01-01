using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// بند ٧ + ٤٠ (قرار المالك ٣٠ ديسمبر «الصح»): إلغاء رحلة وترحيل ركابها إلى رحلة أخرى على نفس الخط.
/// القاعدة المالية المعتمدة:
///  ١) إلغاء الرحلة بعد الترحيل **لا يعكس إيراد التذاكر المنقولة** — الإيراد يبقى في يوميته،
///     ويعكس الإلغاء **مصروفات الرحلة وحدها** (أجر السائق والمشرف والوقود وأي حركة غير مرتبطة بتذكرة).
///  ٢) فرق السعر يُحصَّل على المكتب الذي أصدر التذكرة (نقدًا في خزنة مكتبه)، لا يُلغى ولا يُترك معلّقًا.
///  ٣) **لا يُنقل أحد إن لم تكفِ مقاعد الرحلة البديلة** — لا ترحيل جزئي ولا مقعد مزدوج.
/// كل خطوة تُسجَّل في سجل التدقيق، ولا يُحذف شيء: التذكرة القديمة تُلغى وتُحفظ، والجديدة تُنشأ.
/// </summary>
public sealed class TripTransferService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;
    private readonly TripService _trips;
    private readonly TicketMoveService _moves;

    public TripTransferService(CodeBusDbContext db, AuditService audit, IAppClock clock, TripService trips)
    {
        _db = db; _audit = audit; _clock = clock; _trips = trips;
        _moves = new TicketMoveService(db, audit, clock);
    }

    /// <summary>رحلة بديلة مقترحة: مقاعدها الفارغة وسعرها وهل تكفي ركاب الرحلة الملغاة.</summary>
    public sealed record Option(int TripId, string Line, DateTime DepartureUtc, string BusNumber,
        int Capacity, int FreeSeats, decimal Price, bool Fits);

    /// <summary>خطة الترحيل قبل التنفيذ: عدد الركاب، المقاعد المتاحة، فرق السعر الإجمالي، والبدائل.</summary>
    public sealed record Plan(int FromTripId, string FromCode, string Line, DateTime FromDepartureUtc,
        int Passengers, decimal PaidTotal, IReadOnlyList<Option> Options)
    {
        public bool AnyFits => Options.Any(o => o.Fits);
    }

    public sealed record Outcome(int Moved, decimal Collected, decimal PaidTransferred, int ReversedMovements,
        decimal ReversedAmount, string TargetCode, DateTime TargetDepartureUtc, IReadOnlyList<string> Failures);

    /// <summary>خطة الترحيل — قراءة فقط، تُعرض للمالك قبل أي تنفيذ.</summary>
    public async Task<Plan> PlanAsync(int fromTripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == fromTripId, ct)
                   ?? throw new InvalidOperationException("الرحلة غير موجودة.");
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == fromTripId && t.Status == TicketStatus.Issued).ToListAsync(ct);
        var now = _clock.UtcNow;
        var candidates = await _db.Trips.AsNoTracking()
            .Where(t => t.Id != fromTripId && t.LineName == trip.LineName && t.Status == TripStatus.Scheduled
                        && t.DepartureAtUtc > now)
            .OrderBy(t => t.DepartureAtUtc).ToListAsync(ct);
        var ids = candidates.Select(c => c.Id).ToList();
        var takenByTrip = await _db.SeatAllocations.AsNoTracking()
            .Where(a => ids.Contains(a.TripId))
            .GroupBy(a => a.TripId).Select(g => new { TripId = g.Key, Taken = g.Count() }).ToListAsync(ct);
        var takenMap = takenByTrip.ToDictionary(x => x.TripId, x => x.Taken);
        var options = candidates.Select(c =>
        {
            var taken = takenMap.GetValueOrDefault(c.Id);
            var free = Math.Max(0, c.SeatCapacity - taken);
            return new Option(c.Id, c.LineName, c.DepartureAtUtc, c.BusNumber, c.SeatCapacity, free,
                decimal.Round(c.TicketPrice, 2), free >= tickets.Count);
        }).ToList();
        return new Plan(trip.Id, trip.Code, trip.LineName, trip.DepartureAtUtc, tickets.Count,
            decimal.Round(tickets.Sum(t => t.PaidAmount), 2), options);
    }

    /// <summary>تنفيذ الترحيل ثم إلغاء الرحلة بالمصروفات وحدها.</summary>
    public async Task<OperationResult<Outcome>> TransferAsync(Actor actor, int fromTripId, int toTripId,
        CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ChangeTripStatus))
            return OperationResult<Outcome>.Fail("ترحيل ركاب رحلة وإلغاؤها من صلاحية المالك أو المدير فقط.", "forbidden");

        var from = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == fromTripId, ct);
        if (from is null) return OperationResult<Outcome>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(from.OfficeId))
            return OperationResult<Outcome>.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");
        if (from.Status is TripStatus.Cancelled or TripStatus.Completed)
            return OperationResult<Outcome>.Fail("الرحلة ملغاة أو مكتملة بالفعل — لا يُرحَّل منها أحد.", "trip_closed");

        var to = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == toTripId, ct);
        if (to is null) return OperationResult<Outcome>.Fail("الرحلة البديلة غير موجودة.", "target_not_found");
        if (to.Id == from.Id) return OperationResult<Outcome>.Fail("اختر رحلة بديلة غير الرحلة نفسها.", "same_trip");
        if (!string.Equals(to.LineName, from.LineName, StringComparison.Ordinal))
            return OperationResult<Outcome>.Fail($"الترحيل على نفس الخط فقط ({from.LineName}).", "different_line");
        if (to.Status != TripStatus.Scheduled)
            return OperationResult<Outcome>.Fail($"الرحلة البديلة {to.Status.Ar()} — لا يُرحَّل إليها.", "target_closed");
        if (to.DepartureAtUtc <= _clock.UtcNow)
            return OperationResult<Outcome>.Fail("الرحلة البديلة انطلق موعدها — اختر رحلة قادمة.", "target_departed");

        var tickets = await _db.Tickets.Where(t => t.TripId == fromTripId && t.Status == TicketStatus.Issued)
            .OrderBy(t => t.SeatNumber).ToListAsync(ct);
        if (tickets.Count == 0)
            return OperationResult<Outcome>.Fail("لا ركاب على هذه الرحلة — لا شيء يُرحَّل (يمكنك إلغاؤها مباشرة).", "no_passengers");

        // القاعدة ٣: لا ترحيل جزئي. تُحسب المقاعد الفارغة قبل لمس أي تذكرة.
        var taken = await _db.SeatAllocations.AsNoTracking().CountAsync(a => a.TripId == toTripId, ct);
        var free = Math.Max(0, to.SeatCapacity - taken);
        if (free < tickets.Count)
            return OperationResult<Outcome>.Fail(
                $"المقاعد لا تكفي: {tickets.Count} راكبًا والمتاح في الرحلة البديلة {free} مقعدًا — لم يُنقل أحد ولم تُلغَ الرحلة.",
                "seats_short");

        var failures = new List<string>();
        var moved = 0;
        var collected = 0m;
        var paidTransferred = 0m;
        foreach (var t in tickets)
        {
            var res = await _moves.MoveAsync(actor, t.Id, toTripId, ct);
            if (res.Succeeded)
            {
                moved++;
                collected += res.Value!.Collected;
                paidTransferred += res.Value!.PaidTransferred;
            }
            else
            {
                failures.Add($"{t.TicketNumber}: {res.Error}");
            }
        }

        var cancelled = await _trips.CancelExpensesOnlyAsync(actor, fromTripId, ct);
        if (!cancelled.Succeeded)
            return OperationResult<Outcome>.Fail($"نُقل {moved} راكبًا لكن إلغاء الرحلة لم يتم: {cancelled.Error}", "cancel_failed");

        var outcome = new Outcome(moved, decimal.Round(collected, 2), decimal.Round(paidTransferred, 2),
            cancelled.Value.Count, cancelled.Value.Amount, to.Code, to.DepartureAtUtc, failures);
        _audit.Log(actor, "ترحيل ركاب رحلة وإلغاؤها", "Trip", fromTripId.ToString(),
            $"رحلة {from.Code} ← {to.Code} ({to.LineName} · {Fmt.DateTime12(to.DepartureAtUtc)}) · " +
            $"نُقل {moved} من {tickets.Count} · المحصّل المُرحَّل {Fmt.Money(paidTransferred)} · " +
            $"فرق سعر محصَّل على المكاتب {Fmt.Money(outcome.Collected)} · " +
            $"عُكست مصروفات الرحلة فقط {outcome.ReversedMovements} حركة بمبلغ {Fmt.Money(outcome.ReversedAmount)} · " +
            $"إيراد التذاكر المنقولة لم يُعكس (قرار المالك)" +
            (failures.Count == 0 ? "" : " · فشل: " + string.Join(" | ", failures)));
        await _db.SaveChangesAsync(ct);
        return OperationResult<Outcome>.Ok(outcome);
    }
}
