using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// طلب مقعد من مكتب آخر (أمر المالك ٢٦ ديسمبر — الفكرة ٣ من ست).
/// القواعد: لا حجز بلا قبول · لا يُغيَّر حجز قائم · عند القبول تُصدر التذاكر باسم المكتب الطالب
/// ويُقيَّد المبلغ في خزنته هو · الطلب يظهر في سجل الطرفين · لا حذف (الإلغاء بحالة).
/// </summary>
public sealed class SeatRequestService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public SeatRequestService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS SeatRequests (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, TripId INTEGER NOT NULL DEFAULT 0, TripCode TEXT NULL,
  FromOfficeId INTEGER NOT NULL DEFAULT 0, FromOfficeName TEXT NULL, ToOfficeId INTEGER NOT NULL DEFAULT 0,
  ToOfficeName TEXT NULL, Count INTEGER NOT NULL DEFAULT 0, PassengerName TEXT NULL, Note TEXT NULL,
  Status TEXT NOT NULL DEFAULT 'pending', CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  CreatedByName TEXT NULL, DecidedAtUtc TEXT NULL, DecidedByName TEXT NULL, DecisionNote TEXT NULL,
  TicketNumbers TEXT NULL, Amount TEXT NOT NULL DEFAULT '0', SettledAtUtc TEXT NULL, SettledByName TEXT NULL, SettlementRef TEXT NULL);", ct);
        }
        catch { /* القاعدة الحيّة تُنشئها في DatabaseInitializer */ }
    }

    /// <summary>إنشاء طلب: المكتب الطالب يطلب عدد مقاعد في رحلة مكتب آخر.</summary>
    public async Task<(bool Ok, string Message, int Id)> CreateAsync(Actor actor, int tripId, int count,
        string? passengerName, string? note, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (actor.OfficeId is not int fromOffice) return (false, "لا مكتب لهذا المستخدم.", 0);
        if (count < 1 || count > 20) return (false, "عدد المقاعد من ١ إلى ٢٠.", 0);
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return (false, "الرحلة غير موجودة.", 0);
        if (trip.OfficeId == fromOffice) return (false, "هذه الرحلة لمكتبك — احجز مباشرة من شاشة البيع.", 0);
        if (trip.Status == TripStatus.Cancelled) return (false, "الرحلة ملغاة.", 0);

        var fromName = await _db.Offices.AsNoTracking().Where(o => o.Id == fromOffice).Select(o => o.Name).FirstOrDefaultAsync(ct);
        var toName = await _db.Offices.AsNoTracking().Where(o => o.Id == trip.OfficeId).Select(o => o.Name).FirstOrDefaultAsync(ct);
        var req = new SeatRequest
        {
            TripId = trip.Id, TripCode = trip.Code, FromOfficeId = fromOffice, FromOfficeName = fromName,
            ToOfficeId = trip.OfficeId, ToOfficeName = toName, Count = count,
            PassengerName = string.IsNullOrWhiteSpace(passengerName) ? null : passengerName!.Trim(),
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            Status = "pending", CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId, CreatedByName = actor.UserName
        };
        _db.SeatRequests.Add(req);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب مقعد من مكتب آخر", "SeatRequest", req.Id.ToString(),
            $"من {fromName} إلى {toName} — رحلة {trip.Code} — {count} مقعدًا");
        await _db.SaveChangesAsync(ct);
        return (true, "أُرسل الطلب إلى مكتب الرحلة.", req.Id);
    }

    public sealed record Row(int Id, string TripCode, string FromOffice, string ToOffice, int Count,
        string? Passenger, string? Note, string Status, DateTime CreatedAtUtc, string? DecidedBy,
        DateTime? DecidedAtUtc, string? DecisionNote, string? TicketNumbers, decimal Amount,
        DateTime? SettledAtUtc, string? SettledByName, string? SettlementRef)
    {
        public string StatusName => SeatRequest.StatusName(Status);
    }

    /// <summary>سجل الطرفين: المكتب يرى ما أرسله وما وصل إليه.</summary>
    public async Task<IReadOnlyList<Row>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.SeatRequests.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices)
        {
            if (actor.OfficeId is not int office) return Array.Empty<Row>();
            q = q.Where(r => r.FromOfficeId == office || r.ToOfficeId == office);
        }
        var rows = await q.OrderByDescending(r => r.Id).Take(300).ToListAsync(ct);
        return rows.Select(r => new Row(r.Id, r.TripCode ?? "—", r.FromOfficeName ?? "—", r.ToOfficeName ?? "—",
            r.Count, r.PassengerName, r.Note, r.StatusCode, r.CreatedAtUtc, r.DecidedByName, r.DecidedAtUtc,
            r.DecisionNote, r.TicketNumbers, r.Amount, r.SettledAtUtc, r.SettledByName, r.SettlementRef)).ToList();
    }

    /// <summary>
    /// قبول: يُفتح المقعد للمكتب الطالب (سوق المقاعد)، ثم تُصدر التذاكر باسمه فيُقيَّد المبلغ في خزنته،
    /// ويُسجَّل عليه «مستحق لمكتب الرحلة» بنفس القيمة بلا عمولة. إيراد الرحلة يبقى لمكتب الرحلة في التقارير.
    /// لا قبول مرتين، ولا بعد الرفض، ولا يُغيَّر حجز قائم.
    /// </summary>
    public async Task<(bool Ok, string Message)> AcceptAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var req = await _db.SeatRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return (false, "الطلب غير موجود.");
        if (req.StatusCode != "pending") return (false, "الطلب ليس بانتظار الرد.");
        if (!actor.SeesAllOffices && actor.OfficeId != req.ToOfficeId)
            return (false, "القبول من مكتب الرحلة فقط.");
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == req.TripId, ct);
        if (trip is null) return (false, "الرحلة غير موجودة.");
        if (trip.Status == TripStatus.Cancelled) return (false, "الرحلة ملغاة — لا يمكن القبول.");

        // المقاعد الفارغة في الرحلة (بلا حجز قائم)
        var taken = await _db.SeatAllocations.AsNoTracking().Where(a => a.TripId == req.TripId)
            .Select(a => a.SeatNumber).ToListAsync(ct);
        var free = Enumerable.Range(1, Math.Max(0, trip.SeatCapacity)).Where(n => !taken.Contains(n))
            .Take(req.Count).ToList();
        if (free.Count < req.Count)
            return (false, $"المتاح في الرحلة {free.Count} مقعدًا فقط والمطلوب {req.Count}.");

        // ١) فتح المقاعد للمكتب الطالب — بأمر من مكتب الرحلة نفسه
        var market = new SeatMarketService(_db, _audit, _clock);
        var opened = await market.OpenManyAsync(actor, req.TripId, free, req.FromOfficeId,
            $"طلب مقعد رقم {req.Id} من {req.FromOfficeName}", ct);
        if (!opened.Succeeded) return (false, opened.Error ?? "تعذّر فتح المقاعد للمكتب الطالب.");

        // ٢) إصدار التذاكر باسم المكتب الطالب: المال في خزنته والتذكرة باسمه
        var bookingActor = new Actor(actor.UserId, actor.UserName, actor.Role, actor.Machine, req.FromOfficeId);
        var booking = new BookingService(_db, _clock, _audit);
        var result = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = req.TripId,
            SeatList = string.Join(",", free),
            Count = req.Count,
            PassengerName = string.IsNullOrWhiteSpace(req.PassengerName) ? $"حجز {req.FromOfficeName}" : req.PassengerName!,
            Note = $"طلب مقعد من {req.FromOfficeName} — قبله {actor.UserName}",
            PaidAmount = 0m
        }, bookingActor, ct);
        if (!result.Succeeded || result.Value is null) return (false, result.Error ?? "تعذّر إصدار التذاكر.");

        req.Status = "accepted";
        req.DecidedAtUtc = _clock.UtcNow;
        req.DecidedByName = actor.UserName;
        req.TicketNumbers = string.Join(",", result.Value.Select(t => t.TicketNumber));
        req.Amount = decimal.Round(result.Value.Sum(t => t.Price - t.Discount), 2);
        await _db.SaveChangesAsync(ct);

        // قيد القبول: قيمة التذاكر تخرج من إيراد المكتب الطالب وتصير مستحقًا لمكتب الرحلة في 2070.
        if (req.Amount > 0)
        {
            var entry = new JournalEntry
            {
                EntryDate = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
                CreatedAtUtc = _clock.UtcNow,
                Memo = $"طلب مقعد {req.Id} — رحلة {req.TripCode} — مستحق لمكتب {req.ToOfficeName}",
                SourceType = "seat_request",
                SourceId = req.Id.ToString(),
                OfficeId = req.FromOfficeId == 0 ? null : req.FromOfficeId,
                CreatedBy = actor.UserName,
                Reference = $"JE-SR{req.Id}"
            };
            _db.JournalEntries.Add(entry);
            await _db.SaveChangesAsync(ct);
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "4010", Debit = req.Amount, Credit = 0m, Memo = entry.Memo });
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "2070", Debit = 0m, Credit = req.Amount, Memo = entry.Memo });
            await _db.SaveChangesAsync(ct);
        }
        _audit.Log(actor, "قبول طلب مقعد", "SeatRequest", req.Id.ToString(),
            $"رحلة {req.TripCode} — {req.Count} مقعدًا لـ{req.FromOfficeName} — تذاكر {req.TicketNumbers} — مستحق {Fmt.Money(req.Amount)} لمكتب {req.ToOfficeName}");
        await _db.SaveChangesAsync(ct);
        return (true, $"قُبل الطلب وأُصدرت {result.Value.Count} تذكرة باسم {req.FromOfficeName}، وسُجّل عليها مستحق {Fmt.Money(req.Amount)} لمكتب الرحلة.");
    }

    public async Task<(bool Ok, string Message)> RejectAsync(Actor actor, int id, string? reason, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var req = await _db.SeatRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return (false, "الطلب غير موجود.");
        if (req.StatusCode != "pending") return (false, "الطلب ليس بانتظار الرد.");
        if (!actor.SeesAllOffices && actor.OfficeId != req.ToOfficeId) return (false, "الرفض من مكتب الرحلة فقط.");
        if (string.IsNullOrWhiteSpace(reason)) return (false, "سبب الرفض مطلوب.");
        req.Status = "rejected";
        req.DecidedAtUtc = _clock.UtcNow;
        req.DecidedByName = actor.UserName;
        req.DecisionNote = reason.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "رفض طلب مقعد", "SeatRequest", req.Id.ToString(), $"رحلة {req.TripCode} — السبب: {reason.Trim()}");
        await _db.SaveChangesAsync(ct);
        return (true, "رُفض الطلب وسُجّل السبب.");
    }

    /// <summary>
    /// تسوية المستحق بين المكتبين: يُعلَّم الطلب مسوّى بتاريخه ومن سوّاه، ويُسجَّل في سجل التغيير.
    /// لا حذف ولا مسّ بأي قيد قديم.
    /// </summary>
    public async Task<(bool Ok, string Message)> SettleAsync(Actor actor, int id, string? reference, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var req = await _db.SeatRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return (false, "الطلب غير موجود.");
        if (req.StatusCode != "accepted") return (false, "لا تُسوّى إلا الطلبات المقبولة.");
        if (req.SettledAtUtc is not null) return (false, "الطلب مسوّى بالفعل.");
        if (!actor.SeesAllOffices) return (false, "التسوية من الإدارة (المالك أو المدير).");
        req.SettledAtUtc = _clock.UtcNow;
        req.SettledByName = actor.UserName;
        req.SettlementRef = string.IsNullOrWhiteSpace(reference) ? null : reference!.Trim();
        await _db.SaveChangesAsync(ct);

        // قيد التسوية: يُقفل المستحق في 2070 ويُقابل بحساب المكتب المقابل — قيدان متقابلان متوازنان.
        if (req.Amount > 0)
        {
            var entry = new JournalEntry
            {
                EntryDate = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
                CreatedAtUtc = _clock.UtcNow,
                Memo = $"تسوية مستحق طلب مقعد {req.Id} — من {req.FromOfficeName} إلى {req.ToOfficeName}",
                SourceType = "seat_request_settlement",
                SourceId = req.Id.ToString(),
                OfficeId = req.ToOfficeId == 0 ? null : req.ToOfficeId,
                CreatedBy = actor.UserName,
                Reference = $"JE-SRS{req.Id}"
            };
            _db.JournalEntries.Add(entry);
            await _db.SaveChangesAsync(ct);
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "2070", Debit = req.Amount, Credit = 0m, Memo = entry.Memo });
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = AccountingService.OfficeCashCode(req.ToOfficeId), Debit = 0m, Credit = req.Amount, Memo = entry.Memo });
            await _db.SaveChangesAsync(ct);
        }
        _audit.Log(actor, "تسوية مستحق بين مكتبين", "SeatRequest", req.Id.ToString(),
            $"رحلة {req.TripCode} — {Fmt.Money(req.Amount)} من {req.FromOfficeName} إلى {req.ToOfficeName}" + (req.SettlementRef is null ? "" : $" — مرجع {req.SettlementRef}"));
        await _db.SaveChangesAsync(ct);
        return (true, "سُجّلت التسوية بين المكتبين.");
    }

    /// <summary>إلغاء الطالب قبل الرد — بحالة لا بحذف.</summary>
    public async Task<(bool Ok, string Message)> CancelAsync(Actor actor, int id, string? reason, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var req = await _db.SeatRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return (false, "الطلب غير موجود.");
        if (req.StatusCode != "pending") return (false, "لا يُلغى إلا طلب بانتظار الرد.");
        if (!actor.SeesAllOffices && actor.OfficeId != req.FromOfficeId) return (false, "الإلغاء من المكتب الطالب فقط.");
        req.Status = "canceled";
        req.DecidedAtUtc = _clock.UtcNow;
        req.DecidedByName = actor.UserName;
        req.DecisionNote = string.IsNullOrWhiteSpace(reason) ? "ألغاه المكتب الطالب" : reason!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء طلب مقعد", "SeatRequest", req.Id.ToString(), req.DecisionNote);
        await _db.SaveChangesAsync(ct);
        return (true, "أُلغي الطلب (بلا حذف).");
    }
}
