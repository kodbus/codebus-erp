using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// موافقات الخصم فوق السقف: طلب → موافقة مدير → إصدار مرة واحدة خلال ٣٠ دقيقة.
/// لا يعتمد أحد طلبه · الرفض برسِبة مكتوبة · أي تغيير في المقعد أو السعر أو الرحلة يُبطل الموافقة ·
/// كل خطوة في سجل التدقيق · وإن لم يوجد مدير: الموظف يسحب طلبه ويبيع بالسعر النظامي.
/// </summary>
public sealed class DiscountApprovalService
{
    public static readonly TimeSpan ValidFor = TimeSpan.FromMinutes(30);
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public DiscountApprovalService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS DiscountApprovals (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, TripId INTEGER NOT NULL, TripCode TEXT NOT NULL DEFAULT '',
  SeatNumber INTEGER NOT NULL DEFAULT 0, PassengerName TEXT NOT NULL DEFAULT '', PassengerPhone TEXT NULL,
  PriceBefore TEXT NOT NULL DEFAULT '0', PriceAfter TEXT NOT NULL DEFAULT '0', DiscountAmount TEXT NOT NULL DEFAULT '0',
  DiscountPercent TEXT NOT NULL DEFAULT '0', Reason TEXT NOT NULL DEFAULT '', OfficeId INTEGER NOT NULL DEFAULT 0,
  RequestedByUserId INTEGER NOT NULL DEFAULT 0, RequestedByName TEXT NOT NULL DEFAULT '', RequestedAtUtc TEXT NOT NULL,
  Status TEXT NOT NULL DEFAULT 'pending', DecidedByUserId INTEGER NULL, DecidedByName TEXT NULL, DecidedAtUtc TEXT NULL,
  DecisionNote TEXT NULL, UsedAtUtc TEXT NULL, TicketId INTEGER NULL);", ct);
    }

    public async Task<IReadOnlyList<DiscountApproval>> ListAsync(string tab, int userId, bool seesAll, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.DiscountApprovals.AsNoTracking().AsQueryable();
        if (!seesAll) q = q.Where(x => x.RequestedByUserId == userId);
        q = tab switch
        {
            "pending" => q.Where(x => x.Status == "pending"),
            "approved" => q.Where(x => x.Status == "approved" || x.Status == "used"),
            "rejected" => q.Where(x => x.Status == "rejected"),
            _ => q
        };
        return await q.OrderByDescending(x => x.Id).Take(200).ToListAsync(ct);
    }

    public async Task<(bool Ok, string Message, int Id)> RequestAsync(Actor actor, int tripId, int seat, string? passenger,
        string? phone, decimal price, decimal discount, string? reason, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return (false, "الرحلة غير موجودة.", 0);
        if (price <= 0) return (false, "سعر التذكرة صفر — لا خصم عليه.", 0);
        if (discount <= 0) return (false, "لا خصم في الطلب.", 0);
        if (discount > price) discount = price;
        if (string.IsNullOrWhiteSpace(reason) || reason!.Trim().Length < 3)
            return (false, "سبب الخصم مطلوب (٣ أحرف على الأقل) — المدير يحتاج أن يعرف لماذا.", 0);

        var row = new DiscountApproval
        {
            TripId = trip.Id,
            TripCode = trip.Code,
            SeatNumber = seat,
            PassengerName = (passenger ?? "").Trim(),
            PassengerPhone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim(),
            PriceBefore = decimal.Round(price, 2),
            PriceAfter = decimal.Round(price - discount, 2),
            DiscountAmount = decimal.Round(discount, 2),
            DiscountPercent = price > 0 ? decimal.Round(discount * 100m / price, 2) : 0m,
            Reason = reason!.Trim(),
            OfficeId = actor.OfficeId ?? trip.OfficeId,
            RequestedByUserId = actor.UserId,
            RequestedByName = actor.UserName,
            RequestedAtUtc = _clock.UtcNow,
            Status = "pending"
        };
        _db.DiscountApprovals.Add(row);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب موافقة على خصم", "DiscountApproval", row.Id.ToString(),
            $"رحلة {row.TripCode} · مقعد {row.SeatNumber} · خصم {row.DiscountAmount} من {row.PriceBefore} · {row.Reason}");
        await _db.SaveChangesAsync(ct);
        return (true, "أُرسل الطلب إلى المدير. البيع بالسعر النظامي حتى تأتي الموافقة.", row.Id);
    }

    /// <summary>موافقة أو رفض — لا يعتمد أحد طلبه، والرفض يحتاج سببًا مكتوبًا.</summary>
    public async Task<(bool Ok, string Message)> DecideAsync(Actor actor, int id, bool approve, string? note, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var row = await _db.DiscountApprovals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return (false, "الطلب غير موجود.");
        if (row.Status != "pending") return (false, "هذا الطلب لم يبقَ معلّقًا.");
        if (row.RequestedByUserId == actor.UserId) return (false, "لا يعتمد أحد طلبه.");
        if (!Permissions.Has(actor.Role, Capability.CancelTicket) && actor.Role != Role.Owner)
            return (false, "اعتماد الخصم للمدير أو المالك.");
        if (!approve && string.IsNullOrWhiteSpace(note))
            return (false, "الرفض يحتاج سببًا مكتوبًا يظهر للموظف.");

        row.Status = approve ? "approved" : "rejected";
        row.DecidedByUserId = actor.UserId;
        row.DecidedByName = actor.UserName;
        row.DecidedAtUtc = _clock.UtcNow;
        row.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, approve ? "موافقة على خصم" : "رفض خصم", "DiscountApproval", row.Id.ToString(),
            $"رحلة {row.TripCode} · مقعد {row.SeatNumber} · {row.DiscountAmount} — {row.DecisionNote}");
        await _db.SaveChangesAsync(ct);
        return (true, approve ? "اعتُمد الخصم — صالح ٣٠ دقيقة لهذه العملية وحدها." : "رُفض الطلب وسيظهر السبب للموظف.");
    }

    /// <summary>سحب الطلب — حتى لا يبقى معلّقًا بلا مدير.</summary>
    public async Task<(bool Ok, string Message)> WithdrawAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var row = await _db.DiscountApprovals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return (false, "الطلب غير موجود.");
        if (row.RequestedByUserId != actor.UserId && actor.Role != Role.Owner) return (false, "السحب لصاحب الطلب.");
        if (row.Status is not ("pending" or "approved")) return (false, "لا يمكن سحب هذا الطلب.");
        row.Status = "withdrawn";
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "سحب طلب خصم", "DiscountApproval", row.Id.ToString(), $"رحلة {row.TripCode} · مقعد {row.SeatNumber}");
        await _db.SaveChangesAsync(ct);
        return (true, "سُحب الطلب. يمكنك البيع بالسعر النظامي.");
    }

    /// <summary>
    /// يتحقق أن الموافقة تخص هذه العملية بالضبط وأنها سارية، ثم يستهلكها.
    /// أي اختلاف في الرحلة أو المقعد أو السعر يُبطلها.
    /// </summary>
    public async Task<(bool Ok, string Message)> ConsumeAsync(int approvalId, int tripId, int seat, decimal price, decimal discount, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var row = await _db.DiscountApprovals.FirstOrDefaultAsync(x => x.Id == approvalId, ct);
        if (row is null) return (false, "الموافقة غير موجودة.");
        if (row.Status != "approved") return (false, "لا موافقة سارية على هذا الخصم.");
        if (row.DecidedAtUtc is DateTime decided && _clock.UtcNow - decided > ValidFor)
            return (false, "انتهت صلاحية الموافقة (٣٠ دقيقة) — يُطلب طلب جديد.");
        if (row.TripId != tripId) return (false, "الموافقة لرحلة أخرى — تُلغى ويُطلب من جديد.");
        if (row.SeatNumber != seat) return (false, "الموافقة لمقعد آخر — تُلغى ويُطلب من جديد.");
        if (Math.Abs(row.PriceBefore - decimal.Round(price, 2)) > 0.01m) return (false, "سعر التذكرة تغيّر — الموافقة لا تصلح.");
        if (Math.Abs(row.DiscountAmount - decimal.Round(discount, 2)) > 0.01m) return (false, "قيمة الخصم تختلف عن الموافقة.");
        return (true, row.DecidedByName ?? "");
    }

    public async Task MarkUsedAsync(int approvalId, int ticketId, CancellationToken ct = default)
    {
        var row = await _db.DiscountApprovals.FirstOrDefaultAsync(x => x.Id == approvalId, ct);
        if (row is null) return;
        row.Status = "used";
        row.UsedAtUtc = _clock.UtcNow;
        row.TicketId = ticketId;
        await _db.SaveChangesAsync(ct);
    }

    public async Task<int> PendingCountAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        return await _db.DiscountApprovals.CountAsync(x => x.Status == "pending", ct);
    }
}
