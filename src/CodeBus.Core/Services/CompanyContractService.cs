using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// عقود نقل الشركات (أمر المالك ٢٥ ديسمبر): عقد بسعر متفق لكل مقعد على خط (أو كل الخطوط)،
/// وتُحمَّل تذاكر العقد على حساب الشركة بدل النقد، بكشف حساب شهري. لا حذف: تعطيل وإلغاء بقيد عكسي.
/// </summary>
public sealed class CompanyContractService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public CompanyContractService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public sealed record ChargeRow(int Id, string TicketNumber, string LineName, decimal Amount, DateTime AtUtc,
        bool Reversed, string? ReverseReason);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS CompanyContracts (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Code TEXT NOT NULL DEFAULT '',
  CompanyName TEXT NOT NULL DEFAULT '',
  TaxNumber TEXT NULL, ContactName TEXT NULL, ContactPhone TEXT NULL,
  LineName TEXT NULL,
  SeatPrice TEXT NOT NULL DEFAULT '0',
  MonthlyCreditLimit TEXT NOT NULL DEFAULT '0',
  StartDateUtc TEXT NOT NULL, EndDateUtc TEXT NULL,
  IsActive INTEGER NOT NULL DEFAULT 1, Note TEXT NULL,
  OfficeId INTEGER NOT NULL DEFAULT 0, CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  CreatedAtUtc TEXT NOT NULL);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS CompanyContractCharges (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  ContractId INTEGER NOT NULL, TicketId INTEGER NOT NULL,
  TicketNumber TEXT NOT NULL DEFAULT '', Amount TEXT NOT NULL DEFAULT '0',
  AtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0, Note TEXT NULL,
  ReversedAtUtc TEXT NULL, ReverseReason TEXT NULL);", ct);
    }

    public async Task<IReadOnlyList<CompanyContract>> ListAsync(int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.CompanyContracts.AsNoTracking().AsQueryable();
        if (officeId is int oid) q = q.Where(c => c.OfficeId == oid);
        return await q.OrderByDescending(c => c.IsActive).ThenBy(c => c.CompanyName).ToListAsync(ct);
    }

    public async Task<CompanyContract?> FindAsync(int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.CompanyContracts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    public async Task<OperationResult<CompanyContract>> CreateAsync(Actor actor, string? companyName, string? taxNumber,
        string? contactName, string? contactPhone, string? lineName, decimal seatPrice, decimal monthlyCreditLimit,
        string? startDate, string? endDate, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<CompanyContract>.Fail("إدارة عقود الشركات من صلاحية الحجز أو أعلى.", "forbidden");

        var name = (companyName ?? "").Trim();
        if (name.Length < 3) return OperationResult<CompanyContract>.Fail("اسم الشركة مطلوب.", "invalid_company");
        if (seatPrice <= 0) return OperationResult<CompanyContract>.Fail("سعر المقعد المتفق عليه مطلوب وأكبر من صفر.", "invalid_price");
        if (monthlyCreditLimit < 0) return OperationResult<CompanyContract>.Fail("حد الائتمان لا يكون سالبًا.", "invalid_limit");

        DateTime ParseDate(string? s, DateTime fallback) =>
            DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : fallback;

        var now = _clock.UtcNow;
        var start = ParseDate(startDate, now.Date);
        DateTime? end = string.IsNullOrWhiteSpace(endDate) ? null : ParseDate(endDate, now.Date);
        if (end is not null && end < start)
            return OperationResult<CompanyContract>.Fail("تاريخ النهاية قبل البداية.", "invalid_period");

        var year = Fmt.ToCairo(now).Year;
        var prefix = $"CC-{year}-";
        var last = await _db.CompanyContracts.AsNoTracking().Where(c => c.Code.StartsWith(prefix))
            .OrderByDescending(c => c.Code).Select(c => c.Code).FirstOrDefaultAsync(ct);
        var seq = 1;
        if (last is not null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;

        var contract = new CompanyContract
        {
            Code = prefix + seq.ToString("0000"),
            CompanyName = name,
            TaxNumber = string.IsNullOrWhiteSpace(taxNumber) ? null : taxNumber!.Trim(),
            ContactName = string.IsNullOrWhiteSpace(contactName) ? null : contactName!.Trim(),
            ContactPhone = string.IsNullOrWhiteSpace(contactPhone) ? null : contactPhone!.Trim(),
            LineName = string.IsNullOrWhiteSpace(lineName) ? null : lineName!.Trim(),
            SeatPrice = decimal.Round(seatPrice, 2),
            MonthlyCreditLimit = decimal.Round(monthlyCreditLimit, 2),
            StartDateUtc = start,
            EndDateUtc = end,
            IsActive = true,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            OfficeId = actor.OfficeId ?? 0,
            CreatedByUserId = actor.UserId,
            CreatedAtUtc = now
        };
        _db.CompanyContracts.Add(contract);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إنشاء عقد شركة", "CompanyContract", contract.Id.ToString(),
            $"{contract.Code} — {contract.CompanyName} — {Fmt.Money(contract.SeatPrice)} للمقعد");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CompanyContract>.Ok(contract);
    }

    public async Task<OperationResult> SetActiveAsync(Actor actor, int id, bool active, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult.Fail("إدارة عقود الشركات من صلاحية الحجز أو أعلى.", "forbidden");
        var contract = await _db.CompanyContracts.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (contract is null) return OperationResult.Fail("العقد غير موجود.", "not_found");
        contract.IsActive = active;
        _audit.Log(actor, active ? "تنشيط عقد شركة" : "تعطيل عقد شركة", "CompanyContract", id.ToString(), contract.CompanyName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>سعر المقعد من العقد: عقد الخط المحدد يتقدّم على عقد «كل الخطوط».</summary>
    public async Task<CompanyContract?> PriceForAsync(string? lineName, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var now = _clock.UtcNow;
        var active = await _db.CompanyContracts.AsNoTracking()
            .Where(c => c.IsActive && c.StartDateUtc <= now && (c.EndDateUtc == null || c.EndDateUtc >= now))
            .ToListAsync(ct);
        if (active.Count == 0) return null;
        var line = (lineName ?? "").Trim();
        return active.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.LineName) && c.LineName == line)
               ?? active.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.LineName));
    }

    /// <summary>تحميل تذكرة على العقد: تُشترط غير مدفوعة وغير محمَّلة سابقًا (لا ازدواج).</summary>
    public async Task<OperationResult<CompanyContractCharge>> ChargeAsync(Actor actor, int contractId, int ticketId,
        string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<CompanyContractCharge>.Fail("تحميل التذاكر على العقود من صلاحية الحجز أو أعلى.", "forbidden");
        var contract = await _db.CompanyContracts.FirstOrDefaultAsync(c => c.Id == contractId, ct);
        if (contract is null) return OperationResult<CompanyContractCharge>.Fail("العقد غير موجود.", "not_found");
        if (!contract.IsActive) return OperationResult<CompanyContractCharge>.Fail("العقد معطّل.", "contract_inactive");
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<CompanyContractCharge>.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status != TicketStatus.Issued)
            return OperationResult<CompanyContractCharge>.Fail("التذكرة ليست سارية.", "not_issued");
        if (ticket.PaidAmount > 0)
            return OperationResult<CompanyContractCharge>.Fail("التذكرة مدفوعة — لا تُحمَّل على عقد.", "already_paid");
        if (!actor.CanAccessOffice(ticket.OfficeId))
            return OperationResult<CompanyContractCharge>.Fail("هذه التذكرة تخص مكتبًا آخر.", "forbidden_office");

        var existing = await _db.CompanyContractCharges.AsNoTracking()
            .FirstOrDefaultAsync(c => c.TicketId == ticketId && c.ReversedAtUtc == null, ct);
        if (existing is not null)
            return OperationResult<CompanyContractCharge>.Fail("هذه التذكرة محمَّلة على عقد بالفعل.", "already_charged");

        var charge = new CompanyContractCharge
        {
            ContractId = contract.Id,
            TicketId = ticket.Id,
            TicketNumber = ticket.TicketNumber,
            Amount = decimal.Round(contract.SeatPrice, 2),
            AtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim()
        };
        _db.CompanyContractCharges.Add(charge);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحميل تذكرة على عقد شركة", "CompanyContract", contract.Id.ToString(),
            $"{contract.CompanyName} — تذكرة {ticket.TicketNumber} — {Fmt.Money(charge.Amount)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CompanyContractCharge>.Ok(charge);
    }

    public async Task<IReadOnlyList<ChargeRow>> StatementAsync(int contractId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var charges = await _db.CompanyContractCharges.AsNoTracking()
            .Where(c => c.ContractId == contractId).OrderByDescending(c => c.Id).Take(1000).ToListAsync(ct);
        if (charges.Count == 0) return Array.Empty<ChargeRow>();
        var ticketIds = charges.Select(c => c.TicketId).Distinct().ToList();
        var lines = await _db.Tickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id))
            .Select(t => new { t.Id, t.TripId }).ToListAsync(ct);
        var tripIds = lines.Select(l => l.TripId).Distinct().ToList();
        var tripLines = await _db.Trips.AsNoTracking().Where(t => tripIds.Contains(t.Id))
            .Select(t => new { t.Id, t.LineName }).ToListAsync(ct);
        return charges.Select(c =>
        {
            var tripId = lines.FirstOrDefault(l => l.Id == c.TicketId)?.TripId ?? 0;
            var line = tripLines.FirstOrDefault(t => t.Id == tripId)?.LineName ?? "";
            return new ChargeRow(c.Id, c.TicketNumber, line, c.Amount, c.AtUtc, c.ReversedAtUtc is not null, c.ReverseReason);
        }).ToList();
    }
}
