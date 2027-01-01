using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الحوادث والتعويضات (البند ٢٣): مستند لكل حادث مركبة، مع قيمة الأضرار والتعويض المستحق لنا،
/// وترحيل الأضرار مصروفًا على خزينة مكتب المركبة بزر صريح ومرة واحدة.
/// تعويض الطرف الآخر لنا يُحفظ في المستند ولا يُرحَّل إيرادًا حتى يحدد المالك أساس المحاسبة.
/// </summary>
public sealed class AccidentService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AccidentService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed class AccidentInput
    {
        public int BusId { get; set; }
        public int? DriverId { get; set; }
        public string? Date { get; set; }
        public string? Time { get; set; }
        public string? Location { get; set; }
        public string? Description { get; set; }
        public string? OtherParty { get; set; }
        public string? PoliceReportNo { get; set; }
        public int Fault { get; set; }
        public decimal DamageCost { get; set; }
        public decimal CompensationDue { get; set; }
        public decimal CompensationPaid { get; set; }
        public string? Note { get; set; }
    }

    public async Task<List<FleetAccident>> ListAsync(Actor actor, int? busId = null, CancellationToken ct = default)
    {
        var q = _db.FleetAccidents.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(a => a.OfficeId == oid);
        if (busId is int b) q = q.Where(a => a.BusId == b);
        return await q.OrderByDescending(a => a.OccurredAtUtc).Take(200).ToListAsync(ct);
    }

    public async Task<OperationResult<FleetAccident>> CreateAsync(Actor actor, AccidentInput input, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<FleetAccident>.Fail("تسجيل الحوادث من صلاحية إدارة الأسطول.", "forbidden");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == input.BusId, ct);
        if (bus is null) return OperationResult<FleetAccident>.Fail("الحافلة غير موجودة.", "bus_not_found");
        if (string.IsNullOrWhiteSpace(input.Description) || input.Description!.Trim().Length < 5)
            return OperationResult<FleetAccident>.Fail("وصف الحادث مطلوب.", "invalid_description");
        if (input.DamageCost < 0 || input.CompensationDue < 0 || input.CompensationPaid < 0)
            return OperationResult<FleetAccident>.Fail("المبالغ لا تكون سالبة.", "invalid_amount");

        var now = _clock.UtcNow;
        DateTime occurred = now;
        if (!string.IsNullOrWhiteSpace(input.Date))
        {
            var date = DateTime.Parse(input.Date!).Date;
            var time = string.IsNullOrWhiteSpace(input.Time) ? "00:00" : input.Time!.Trim();
            if (TimeSpan.TryParse(time, out var ts)) date = date.Add(ts);
            occurred = Fmt.FromCairo(date);
        }

        var acc = new FleetAccident
        {
            Number = $"AC-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            DriverId = input.DriverId is > 0 ? input.DriverId : null,
            OccurredAtUtc = occurred,
            Location = string.IsNullOrWhiteSpace(input.Location) ? null : input.Location!.Trim(),
            Description = input.Description!.Trim(),
            OtherParty = string.IsNullOrWhiteSpace(input.OtherParty) ? null : input.OtherParty!.Trim(),
            PoliceReportNo = string.IsNullOrWhiteSpace(input.PoliceReportNo) ? null : input.PoliceReportNo!.Trim(),
            Fault = (AccidentFault)(input.Fault is >= 0 and <= 2 ? input.Fault : 0),
            DamageCost = decimal.Round(input.DamageCost, 2),
            CompensationDue = decimal.Round(input.CompensationDue, 2),
            CompensationPaid = decimal.Round(input.CompensationPaid, 2),
            Status = AccidentStatus.Open,
            Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note!.Trim(),
            CreatedAtUtc = now,
            CreatedByUserId = actor.UserId
        };
        _db.FleetAccidents.Add(acc);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تسجيل حادث", "FleetAccident", acc.Id.ToString(),
            $"حادث {acc.Number} — حافلة {bus.Number} — أضرار {Fmt.Money(acc.DamageCost)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<FleetAccident>.Ok(acc);
    }

    /// <summary>ترحيل قيمة الأضرار مصروفًا على خزينة مكتب المركبة — مرة واحدة لكل حادث.</summary>
    public async Task<OperationResult<FleetAccident>> PostDamageAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<FleetAccident>.Fail("ترحيل الأضرار من صلاحية إدارة الأسطول.", "forbidden");
        var acc = await _db.FleetAccidents.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (acc is null) return OperationResult<FleetAccident>.Fail("الحادث غير موجود.", "not_found");
        if (acc.ExpenseId is not null) return OperationResult<FleetAccident>.Fail("أضرار هذا الحادث رُحّلت مصروفًا من قبل.", "already_posted");
        if (acc.DamageCost <= 0) return OperationResult<FleetAccident>.Fail("لا قيمة أضرار لترحيلها.", "no_damage");

        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == acc.BusId, ct);
        var expenses = new ExpenseService(_db, _clock, _audit);
        var posted = await expenses.AddAsync(actor, acc.OfficeId, "صيانة", acc.DamageCost,
            $"أضرار حادث {acc.Number} — حافلة {bus?.Number ?? acc.BusId.ToString()}", acc.BusId, ct);
        if (!posted.Succeeded) return OperationResult<FleetAccident>.Fail(posted.Error ?? "تعذّر ترحيل المصروف.", posted.Code);

        acc.ExpenseId = posted.Value!.Id;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "ترحيل أضرار حادث", "FleetAccident", acc.Id.ToString(),
            $"مصروف أضرار الحادث {acc.Number} بمبلغ {Fmt.Money(acc.DamageCost)} على مكتب {acc.OfficeId}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<FleetAccident>.Ok(acc);
    }

    public async Task<OperationResult<FleetAccident>> CloseAsync(Actor actor, int id, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<FleetAccident>.Fail("إغلاق الحوادث من صلاحية إدارة الأسطول.", "forbidden");
        var acc = await _db.FleetAccidents.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (acc is null) return OperationResult<FleetAccident>.Fail("الحادث غير موجود.", "not_found");
        if (acc.Status == AccidentStatus.Closed) return OperationResult<FleetAccident>.Fail("الحادث مغلق بالفعل.", "already_closed");
        acc.Status = AccidentStatus.Closed;
        acc.ClosedAtUtc = _clock.UtcNow;
        acc.ClosedByUserId = actor.UserId;
        if (!string.IsNullOrWhiteSpace(note)) acc.Note = note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إغلاق حادث", "FleetAccident", acc.Id.ToString(), $"إغلاق الحادث {acc.Number}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<FleetAccident>.Ok(acc);
    }
}
