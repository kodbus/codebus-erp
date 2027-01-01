using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// سوق المقاعد بين المكاتب (قرار المالك ٢٥ ديسمبر):
/// مكتب صاحب الرحلة يفتح كرسيًا محددًا لمكتب آخر — الفتح **دائم** بلا رجوع تلقائي،
/// والمكتب الثاني يعيده بضغطة فتعود الحقوق كاملة. المال كله (تذكرة + خزنة + قيد) لمكتب المكتب الذي باع،
/// ولا عمولة ولا مطالبة على مكتب الرحلة. لا فتح لكرسي مبيع أو مثبَّت أو مفتوح لمكتب آخر.
/// </summary>
public sealed class SeatMarketService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public SeatMarketService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public static string StatusName(string status) => status == "returned" ? "أُعيد لصاحبه" : "مفتوح للمكتب";

    public async Task<SeatDelegation?> OpenForSeatAsync(int tripId, int seatNumber, CancellationToken ct = default)
        => await _db.SeatDelegations.AsNoTracking()
            .Where(d => d.TripId == tripId && d.SeatNumber == seatNumber && d.Status == "open")
            .OrderByDescending(d => d.Id).FirstOrDefaultAsync(ct);

    public async Task<OperationResult<SeatDelegation>> OpenAsync(Actor actor, int tripId, int seatNumber,
        int toOfficeId, string? note, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<SeatDelegation>.Fail("الرحلة غير موجودة.", "trip_not_found");
        if (!actor.CanAccessOffice(trip.OfficeId))
            return OperationResult<SeatDelegation>.Fail("فتح الكرسي من صلاحية مكتب الرحلة صاحب الكرسي.", "forbidden");
        if (seatNumber <= 0 || seatNumber > trip.SeatCapacity)
            return OperationResult<SeatDelegation>.Fail($"رقم الكرسي بين ١ و {trip.SeatCapacity}.", "seat_out_of_range");
        if (toOfficeId == trip.OfficeId)
            return OperationResult<SeatDelegation>.Fail("لا يُفتح الكرسي لمكتب الرحلة نفسه.", "same_office");
        var toOffice = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == toOfficeId && o.IsActive, ct);
        if (toOffice is null) return OperationResult<SeatDelegation>.Fail("المكتب المطلوب غير موجود أو غير مفعّل.", "office_not_found");
        var fromOffice = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == trip.OfficeId, ct);

        var sold = await _db.Tickets.AsNoTracking().AnyAsync(t => t.TripId == tripId && t.SeatNumber == seatNumber
            && t.Status == TicketStatus.Issued, ct);
        if (sold) return OperationResult<SeatDelegation>.Fail($"الكرسي {seatNumber} مبيع — لا يُفتح لمكتب آخر.", "seat_sold");
        var allocated = await _db.SeatAllocations.AsNoTracking().AnyAsync(a => a.TripId == tripId && a.SeatNumber == seatNumber, ct);
        if (allocated) return OperationResult<SeatDelegation>.Fail($"الكرسي {seatNumber} محجوز الآن — لا يُفتح.", "seat_taken");
        var held = await new HoldService(_db, _audit, _clock).HasActiveAsync(tripId, seatNumber, ct);
        if (held) return OperationResult<SeatDelegation>.Fail($"الكرسي {seatNumber} عليه تثبيت هاتفي سارٍ — حرّره أولًا.", "seat_held");
        if (await OpenForSeatAsync(tripId, seatNumber, ct) is not null)
            return OperationResult<SeatDelegation>.Fail($"الكرسي {seatNumber} مفتوح لمكتب آخر بالفعل — لا يُفتح لمكتبين.", "already_open");

        var now = _clock.UtcNow;
        var row = new SeatDelegation
        {
            TripId = tripId,
            SeatNumber = seatNumber,
            FromOfficeId = trip.OfficeId,
            FromOfficeName = fromOffice?.Name ?? "مكتب الرحلة",
            ToOfficeId = toOfficeId,
            ToOfficeName = toOffice.Name,
            Status = "open",
            OpenedByUserId = actor.UserId,
            OpenedByName = actor.UserName,
            OpenedAtUtc = now,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            Reference = $"SD-{now:yyyyMMddHHmmss}-{tripId}-{seatNumber}"
        };
        _db.SeatDelegations.Add(row);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "فتح مقعد لمكتب", "SeatDelegation", row.Id.ToString(),
            $"رحلة {trip.LineName} · كرسي {seatNumber} — من {row.FromOfficeName} إلى {row.ToOfficeName}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<SeatDelegation>.Ok(row);
    }

    /// <summary>إعادة الكرسي لصاحبه: من المكتب الذي أُفتح له (أو الإدارة). لا تُعاد حقوق كرسي بيعت تذكرته.</summary>
    /// <summary>
    /// يقرأ أرقام الكراسي من نص حر: «18، 19 20» أو «18-22» أو خليط،
    /// ويقبل الفاصلة العربية والإنجليزية والمسافة والسطر الجديد.
    /// </summary>
    public static (IReadOnlyList<int> Seats, string? Error) ParseSeats(string? raw)
    {
        var text = (raw ?? string.Empty)
            .Replace('،', ',').Replace('؛', ',').Replace(';', ',').Replace('–', '-').Replace('—', '-');
        var seats = new SortedSet<int>();
        foreach (var part in text.Split(new[] { ',', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.Trim();
            if (token.Length == 0) continue;
            var dash = token.IndexOf('-');
            if (dash > 0)
            {
                var a = token[..dash].Trim();
                var b = token[(dash + 1)..].Trim();
                if (!int.TryParse(a, out var from) || !int.TryParse(b, out var to) || from <= 0 || to < from)
                    return (Array.Empty<int>(), $"المدى «{token}» غير مفهوم. اكتبه مثل 18-22.");
                if (to - from > 200) return (Array.Empty<int>(), $"المدى «{token}» طويل جدًا.");
                for (var i = from; i <= to; i++) seats.Add(i);
            }
            else
            {
                if (!int.TryParse(token, out var n) || n <= 0)
                    return (Array.Empty<int>(), $"«{token}» ليس رقم كرسي صحيحًا.");
                seats.Add(n);
            }
        }
        if (seats.Count == 0) return (Array.Empty<int>(), "اكتب رقم كرسي أو أكثر.");
        if (seats.Count > 60) return (Array.Empty<int>(), "الحد الأقصى ٦٠ كرسيًا في العملية الواحدة.");
        return (seats.ToList(), null);
    }

    /// <summary>
    /// فتح عدة كراسي لمكتب آخر في عملية واحدة: يتحقق من كل الأرقام أولًا،
    /// فإن رُفض أي كرسي لا يُنفَّذ شيء (لا تنفيذ جزئي صامت)، ويُعاد بيان المرفوض وسببه.
    /// </summary>
    public async Task<OperationResult<List<SeatDelegation>>> OpenManyAsync(Actor actor, int tripId, IReadOnlyList<int> seatNumbers,
        int toOfficeId, string? note, CancellationToken ct = default)
    {
        if (seatNumbers.Count == 0) return OperationResult<List<SeatDelegation>>.Fail("لا كراسي محددة.", "no_seats");
        var rejected = new List<string>();
        var ok = new List<SeatDelegation>();
        foreach (var seat in seatNumbers)
        {
            var r = await OpenAsync(actor, tripId, seat, toOfficeId, note, ct);
            if (r.Succeeded) { ok.Add(r.Value!); continue; }
            rejected.Add($"الكرسي {seat}: {r.Error}");
            break; // أول رفض يوقف كل شيء — لا تنفيذ جزئي
        }
        if (rejected.Count > 0)
        {
            // تراجع عن أي كرسي فُتح في هذه المحاولة، فلا يبقى نصف عمل.
            foreach (var row in ok)
            {
                try
                {
                    var live = await _db.SeatDelegations.FirstOrDefaultAsync(d => d.Id == row.Id, ct);
                    if (live is not null) { _db.SeatDelegations.Remove(live); }
                }
                catch { }
            }
            if (ok.Count > 0) { try { await _db.SaveChangesAsync(ct); } catch { } }
            return OperationResult<List<SeatDelegation>>.Fail(string.Join(" · ", rejected), "rejected");
        }
        return OperationResult<List<SeatDelegation>>.Ok(ok);
    }

    public async Task<OperationResult<SeatDelegation>> ReturnAsync(Actor actor, int delegationId, string? note, CancellationToken ct = default)
    {
        var row = await _db.SeatDelegations.FirstOrDefaultAsync(d => d.Id == delegationId, ct);
        if (row is null) return OperationResult<SeatDelegation>.Fail("الفتح غير موجود.", "not_found");
        if (row.Status != "open") return OperationResult<SeatDelegation>.Fail("هذا الكرسي أُعيد بالفعل.", "already_returned");
        if (!actor.SeesAllOffices && actor.OfficeId != row.ToOfficeId)
            return OperationResult<SeatDelegation>.Fail("الإعادة من صلاحية المكتب الذي أُفتح له الكرسي.", "forbidden");
        var sold = await _db.Tickets.AsNoTracking().AnyAsync(t => t.TripId == row.TripId && t.SeatNumber == row.SeatNumber
            && t.Status == TicketStatus.Issued, ct);
        if (sold) return OperationResult<SeatDelegation>.Fail("الكرسي بيعت تذكرته — لا يُعاد. إلغاء التذكرة أولًا بقيد عكسي.", "seat_sold");

        var now = _clock.UtcNow;
        row.Status = "returned";
        row.ReturnedByUserId = actor.UserId;
        row.ReturnedByName = actor.UserName;
        row.ReturnedAtUtc = now;
        if (!string.IsNullOrWhiteSpace(note)) row.Note = (row.Note is null ? "" : row.Note + " · ") + note!.Trim();
        _audit.Log(actor, "إعادة مقعد لصاحبه", "SeatDelegation", row.Id.ToString(),
            $"كرسي {row.SeatNumber} — من {row.ToOfficeName} إلى {row.FromOfficeName}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<SeatDelegation>.Ok(row);
    }

    public async Task<IReadOnlyList<SeatDelegation>> ListAsync(Actor actor, int? tripId, CancellationToken ct = default)
    {
        var query = _db.SeatDelegations.AsNoTracking().AsQueryable();
        if (tripId is int id) query = query.Where(d => d.TripId == id);
        if (!actor.SeesAllOffices && actor.OfficeId is int office)
            query = query.Where(d => d.FromOfficeId == office || d.ToOfficeId == office);
        return await query.OrderByDescending(d => d.Id).Take(200).ToListAsync(ct);
    }
}

/// <summary>
/// تنبيه «شارفت على الامتلاء» (أمر المالك ٢٥ ديسمبر): مستوى إشغال الرحلة بالنسبة لسعتها.
/// الحد الافتراضي ٩٠٪ — ممتلئة عند بلوغ السعة، وشارفت على الامتلاء عند تجاوز الحد.
/// </summary>
public static class SeatAlert
{
    public const int DefaultThresholdPercent = 90;

    /// <summary>ok | almost | full</summary>
    public static string Level(int sold, int capacity, int thresholdPercent = DefaultThresholdPercent)
    {
        if (capacity <= 0) return "ok";
        if (sold >= capacity) return "full";
        var pct = sold * 100m / capacity;
        return pct >= Math.Clamp(thresholdPercent, 1, 100) ? "almost" : "ok";
    }

    public static string Label(int sold, int capacity, int thresholdPercent = DefaultThresholdPercent)
    {
        if (capacity <= 0) return "";
        var remaining = Math.Max(0, capacity - sold);
        return Level(sold, capacity, thresholdPercent) switch
        {
            "full" => "ممتلئة",
            "almost" => remaining == 0 ? "ممتلئة" : $"شارفت على الامتلاء — بقي {remaining}",
            _ => ""
        };
    }
}
