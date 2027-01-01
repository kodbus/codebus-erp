using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٦٤: حالة الشحنة وتتبعها العام.
/// التتبع العام يتطلب **كود الشحنة + آخر ٤ أرقام من هاتف المستلم** معًا، ويُقفل الإدخال مؤقتًا
/// بعد ٥ محاولات خاطئة من نفس الجهاز في الساعة. لا يُكشف هاتف كامل ولا بيانات مرسل.
/// </summary>
public sealed class ShipmentTrackingService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public ShipmentTrackingService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record TrackView(string Code, string From, string To, int Pieces, string Status,
        DateTime RegisteredAtUtc, DateTime? LoadedAtUtc, DateTime? DeliveredAtUtc, string ReceiverMasked, decimal? TrustAmount,
        DateTime? ArrivedAtUtc = null, string? ProblemNote = null);

    /// <summary>المفتاح: نفس الجهاز (IP) — ٥ محاولات خاطئة في الساعة تُقفل الإدخال.</summary>
    public static bool IsLocked(string deviceKey, DateTime nowUtc)
    {
        var key = "ship-track-" + deviceKey;
        if (!Attempts.TryGetValue(key, out var list)) return false;
        list.RemoveAll(t => (nowUtc - t).TotalHours >= 1);
        return list.Count >= 5;
    }

    public static void RecordFailure(string deviceKey, DateTime nowUtc)
    {
        var key = "ship-track-" + deviceKey;
        if (!Attempts.TryGetValue(key, out var list)) { list = new List<DateTime>(); Attempts[key] = list; }
        list.Add(nowUtc);
    }

    private static readonly Dictionary<string, List<DateTime>> Attempts = new();

    public async Task<TrackView?> TrackAsync(string? code, string? last4, CancellationToken ct = default)
    {
        var c = (code ?? string.Empty).Trim();
        var l = new string((last4 ?? string.Empty).Where(char.IsDigit).ToArray());
        if (c.Length == 0 || l.Length != 4) return null;
        var s = await _db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Code == c, ct);
        if (s is null) return null;
        var phone = new string((s.ReceiverPhone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (phone.Length < 4 || !phone.EndsWith(l, StringComparison.Ordinal)) return null;
        var from = s.FromStationId is int fId
            ? await _db.Stations.AsNoTracking().Where(x => x.Id == fId).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
        var to = s.ToStationId is int tId
            ? await _db.Stations.AsNoTracking().Where(x => x.Id == tId).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
        var masked = phone.Length >= 4 ? "****" + phone[^4..] : "****";
        return new TrackView(s.Code, from ?? "—", to ?? "—", s.Pieces, Shipment.StatusName(s.Status),
            s.AtUtc, s.LoadedAtUtc, s.DeliveredAtUtc, masked, s.TrustAmount);
    }

    /// <summary>تحميل بالمسح: كود الشحنة يُسجّل «محمّلة» — لا يُنزل حالة سابقة ولا يمسّ المسلَّمة.</summary>
    public async Task<(bool Ok, string Message)> LoadByScanAsync(string? code, string actor, int? tripId = null, CancellationToken ct = default)
    {
        var c = (code ?? string.Empty).Trim();
        if (c.Length == 0) return (false, "امسح كود الشحنة أولًا.");
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Code == c, ct);
        if (s is null) return (false, "لا شحنة بهذا الكود.");
        if (s.StatusCode == "delivered") return (false, "الشحنة مسلَّمة بالفعل.");
        if (s.StatusCode == "loaded") return (false, "الشحنة محمّلة بالفعل.");
        s.Status = "loaded";
        s.LoadedAtUtc = _clock.UtcNow;
        s.LoadedBy = actor;
        s.LoadTripId = tripId;
        // أمر المالك ٣٠ ديسمبر: شحنة تُحمَّل على رحلة بلا رحلة مسجَّلة تُنسب إليها، فيظهر إيرادها في مكسب الرحلة.
        if (tripId is not null && s.TripId is null) s.TripId = tripId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(new Actor(0, actor, Role.BookingClerk, "الشحن"), "تحميل شحنة", "Shipment", s.Code,
            $"حُمّلت بواسطة {actor}" + (tripId is null ? "" : $" · رحلة {tripId}"));
        await _db.SaveChangesAsync(ct);
        return (true, $"سُجّل تحميل الشحنة {s.Code} — {s.Pieces} طردًا.");
    }

    /// <summary>وصول الشحنة إلى موقف الوصول (أمر المالك ٣٠ ديسمبر): زر من المكتب لا تلقائيًا.</summary>
    public async Task<(bool Ok, string Message)> ArriveAsync(int id, string actor, CancellationToken ct = default)
    {
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return (false, "الشحنة غير موجودة.");
        if (s.VoidedAtUtc is not null) return (false, "البوليصة مبطلَة.");
        if (s.StatusCode == "delivered") return (false, "الشحنة مسلَّمة بالفعل.");
        if (s.StatusCode == "arrived") return (false, "الشحنة مسجَّلة واصلة بالفعل.");
        s.Status = "arrived";
        s.ArrivedAtUtc = _clock.UtcNow;
        s.ArrivedBy = actor;
        if (s.LoadedAtUtc is null) { s.LoadedAtUtc = _clock.UtcNow; s.LoadedBy = actor; }
        await _db.SaveChangesAsync(ct);
        _audit.Log(new Actor(0, actor, Role.BookingClerk, "الشحن"), "وصول شحنة", "Shipment", s.Code,
            $"وصلت الشحنة {s.Code} — سجّلها {actor}");
        await _db.SaveChangesAsync(ct);
        return (true, $"سُجّل وصول الشحنة {s.Code}.");
    }

    /// <summary>تسجيل مشكلة على الشحنة بسبب مكتوب، مع حفظ الحالة السابقة للعودة إليها عند الحل.</summary>
    public async Task<(bool Ok, string Message)> ReportProblemAsync(int id, string actor, string? note, CancellationToken ct = default)
    {
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return (false, "الشحنة غير موجودة.");
        if (s.VoidedAtUtc is not null) return (false, "البوليصة مبطلَة.");
        var why = (note ?? string.Empty).Trim();
        if (why.Length < 3) return (false, "سبب المشكلة مطلوب مكتوبًا (٣ أحرف على الأقل).");
        if (s.StatusCode != "problem") s.ProblemPrevStatus = s.StatusCode;
        s.Status = "problem";
        s.ProblemAtUtc = _clock.UtcNow;
        s.ProblemBy = actor;
        s.ProblemNote = why;
        await _db.SaveChangesAsync(ct);
        _audit.Log(new Actor(0, actor, Role.BookingClerk, "الشحن"), "مشكلة شحنة", "Shipment", s.Code,
            $"مشكلة على الشحنة {s.Code}: {why} — سجّلها {actor}");
        await _db.SaveChangesAsync(ct);
        return (true, $"سُجّلت مشكلة على الشحنة {s.Code}.");
    }

    /// <summary>حل المشكلة: تعود الشحنة إلى حالتها السابقة، ويبقى سبب المشكلة أثرًا في السجل.</summary>
    public async Task<(bool Ok, string Message)> ResolveProblemAsync(int id, string actor, CancellationToken ct = default)
    {
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return (false, "الشحنة غير موجودة.");
        if (s.StatusCode != "problem") return (false, "لا مشكلة مسجَّلة على هذه الشحنة.");
        var back = string.IsNullOrWhiteSpace(s.ProblemPrevStatus) ? (s.LoadedAtUtc is null ? "registered" : "loaded") : s.ProblemPrevStatus!;
        s.Status = back;
        s.ProblemPrevStatus = null;
        await _db.SaveChangesAsync(ct);
        _audit.Log(new Actor(0, actor, Role.BookingClerk, "الشحن"), "حل مشكلة شحنة", "Shipment", s.Code,
            $"حُلّت مشكلة الشحنة {s.Code} — عادت إلى «{Shipment.StatusName(back)}» — {actor}");
        await _db.SaveChangesAsync(ct);
        return (true, $"حُلّت المشكلة، والشحنة {s.Code} عادت إلى «{Shipment.StatusName(back)}».");
    }

    /// <summary>
    /// تحصيل أجرة الشحن عند التسليم (أمر المالك ٣٠ ديسمبر): تُقيَّد حركة دخل لكل طريقة في خزينة مكتب
    /// موقف الوصول (أو خزنة المكتب إن لم يكن للموقف مكتب)، ثم تُعلَّم البوليصة مدفوعة.
    /// </summary>
    public async Task<(bool Ok, string Message)> CollectAsync(int id, string actor, decimal cash, decimal wallet,
        decimal insta, int userId, CancellationToken ct = default)
    {
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return (false, "الشحنة غير موجودة.");
        if (s.IsPaid) return (false, "البوليصة مدفوعة بالفعل.");
        var c = decimal.Round(Math.Max(0m, cash), 2);
        var w = decimal.Round(Math.Max(0m, wallet), 2);
        var i = decimal.Round(Math.Max(0m, insta), 2);
        var total = decimal.Round(c + w + i, 2);
        if (total <= 0) return (false, "أدخل المبلغ المحصَّل.");
        var due = decimal.Round(s.Fare ?? s.Amount, 2);
        if (due > 0 && total > due + 0.004m) return (false, $"المحصَّل أكبر من المستحق ({Fmt.Money(due)}).");

        // مكتب التحصيل: مكتب موقف الوصول، وإلا مكتب البوليصة.
        int? officeId = s.OfficeId;
        if (s.ToStationId is int toStation)
        {
            var stOffice = await _db.Stations.AsNoTracking().Where(st => st.Id == toStation)
                .Select(st => st.OfficeId).FirstOrDefaultAsync(ct);
            if (stOffice is > 0) officeId = stOffice;
        }
        var now = _clock.UtcNow;
        void Row(decimal amount, string method, string label)
        {
            if (amount <= 0) return;
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = LedgerDirection.In,
                Amount = amount,
                Method = method,
                Category = "شحن",
                Description = $"تحصيل شحن بوليصة {s.Code} عند التسليم - {label}",
                UserId = userId,
                ReferenceNumber = s.Code,
                OfficeId = officeId
            });
        }
        Row(c, "cash", "نقدي");
        Row(w, "wallet", "محفظة إلكترونية");
        Row(i, "insta", "إنستاباي");
        s.IsPaid = true;
        await _db.SaveChangesAsync(ct);
        _audit.Log(new Actor(userId, actor, Role.BookingClerk, "الشحن"), "تحصيل شحن عند التسليم", "Shipment", s.Code,
            $"حُصّل {Fmt.Money(total)} على البوليصة {s.Code} — نقدي {Fmt.Money(c)} · محفظة {Fmt.Money(w)} · إنستاباي {Fmt.Money(i)}");
        await _db.SaveChangesAsync(ct);
        return (true, $"حُصّل {Fmt.Money(total)} ودخلت الخزينة.");
    }

    /// <summary>تسليم الشحنة، والرجوع عن آخر خطوة بقيد عكسي بسبب.</summary>
    public async Task<(bool Ok, string Message)> DeliverAsync(int id, string actor, string? receivedByName = null,
        string? receivedByPhone = null, CancellationToken ct = default)
    {
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return (false, "الشحنة غير موجودة.");
        if (s.StatusCode == "delivered") return (false, "مسلَّمة بالفعل.");
        s.Status = "delivered";
        s.DeliveredAtUtc = _clock.UtcNow;
        s.DeliveredBy = actor;
        if (!string.IsNullOrWhiteSpace(receivedByName)) s.ReceivedByName = receivedByName!.Trim();
        if (!string.IsNullOrWhiteSpace(receivedByPhone)) s.ReceivedByPhone = receivedByPhone!.Trim();
        if (s.LoadedAtUtc is null) { s.LoadedAtUtc = _clock.UtcNow; s.LoadedBy = actor; }
        await _db.SaveChangesAsync(ct);
        _audit.Log(new Actor(0, actor, Role.BookingClerk, "الشحن"), "تسليم شحنة", "Shipment", s.Code,
            $"سلّمها {actor}" + (s.ReceivedByName is null ? "" : $" · استلمها {s.ReceivedByName}") );
        await _db.SaveChangesAsync(ct);
        return (true, $"سُجّل تسليم الشحنة {s.Code}.");
    }

    /// <summary>
    /// طلب المالك ٢٦ ديسمبر (البند ٥): الطرود التي حُمّلت على رحلة ولم تُسلَّم، ورحلتها انطلقت بالفعل.
    /// لا يُعدّ التنبيه خطأً — هو تذكير فقط، ولا يغيّر أي حالة.
    /// </summary>
    public async Task<IReadOnlyList<Shipment>> LateLoadedAsync(int? officeId = null, int take = 200, CancellationToken ct = default)
    {
        var q = _db.Shipments.AsNoTracking().Where(s => s.Status == "loaded" && s.LoadTripId != null);
        if (officeId is not null) q = q.Where(s => s.OfficeId == officeId);
        var loaded = await q.OrderByDescending(s => s.Id).Take(take).ToListAsync(ct);
        if (loaded.Count == 0) return loaded;
        var now = _clock.UtcNow;
        var ids = loaded.Select(s => s.LoadTripId!.Value).Distinct().ToList();
        var departed = await _db.Trips.AsNoTracking()
            .Where(t => ids.Contains(t.Id) && t.DepartureAtUtc <= now)
            .Select(t => t.Id).ToListAsync(ct);
        var set = departed.ToHashSet();
        return loaded.Where(s => set.Contains(s.LoadTripId!.Value)).ToList();
    }

    public async Task<(bool Ok, string Message)> UndoAsync(int id, string reason, string actor, CancellationToken ct = default)
    {
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return (false, "الشحنة غير موجودة.");
        if (string.IsNullOrWhiteSpace(reason)) return (false, "سبب الرجوع مطلوب.");
        if (s.StatusCode == "delivered")
        {
            s.Status = "loaded";
            s.DeliveredAtUtc = null;
            s.DeliveredBy = null;
        }
        else if (s.StatusCode == "loaded")
        {
            s.Status = "registered";
            s.LoadedAtUtc = null;
            s.LoadedBy = null;
            s.LoadTripId = null;
        }
        else
        {
            return (false, "لا خطوة سابقة تُرجع.");
        }
        s.StatusUndoneAtUtc = _clock.UtcNow;
        s.StatusUndoneReason = $"{reason.Trim()} — {actor}";
        await _db.SaveChangesAsync(ct);
        return (true, "رُجعت آخر خطوة وسُجّل السبب. البوليصة باقية كما هي.");
    }
}
