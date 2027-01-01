using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تعبئات السولار (بتروآب): كل تعبئة تُقيَّد على حساب «مصروف سولار الحافلات» بمركز تكلفة الأتوبيس،
/// والعمولة على حساب «عمولات بتروآب»، والطرف الآخر حساب المورد «بتروآب».
/// الإدخال يدوي الآن، والحقول جاهزة لسحب البيانات من واجهة بتروآب بعد وصول وثيقة الربط.
/// </summary>
public sealed class FuelFillService
{
    public const string DieselAccount = "5080";
    public const string CommissionAccount = "5090";
    public const string SupplierAccount = "2010";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly AccountingService _accounting;

    public FuelFillService(CodeBusDbContext db, IAppClock clock, AuditService audit, AccountingService accounting)
    {
        _db = db; _clock = clock; _audit = audit; _accounting = accounting;
    }

    public sealed record FillRow(FuelLog Fill, string BusNumber, string? Plate, string? CostCenter, string? OfficeName);

    public async Task<IReadOnlyList<FillRow>> ListAsync(int? officeId, DateTime? from, DateTime? to, CancellationToken ct = default)
    {
        var buses = await _db.Buses.AsNoTracking().ToDictionaryAsync(b => b.Id, ct);
        var offices = await _db.Offices.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var q = _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null).AsQueryable();
        if (officeId is not null) q = q.Where(f => f.OfficeId == officeId);
        if (from is not null) q = q.Where(f => f.Date >= from.Value.Date);
        if (to is not null) q = q.Where(f => f.Date < to.Value.Date.AddDays(1));
        var logs = await q.OrderByDescending(f => f.Date).ThenByDescending(f => f.Id).Take(300).ToListAsync(ct);
        return logs.Select(f =>
        {
            buses.TryGetValue(f.BusId, out var bus);
            offices.TryGetValue(f.OfficeId, out var office);
            return new FillRow(f, bus?.Number ?? "—", bus?.PlateNumber, bus?.CostCenter, office);
        }).ToList();
    }

    /// <summary>يضمن وجود حسابَي المصروف والعمولات في الدليل قبل الترحيل (مرة واحدة، بلا مساس بحساب قائم).</summary>
    public async Task EnsureAccountsAsync(CancellationToken ct = default)
    {
        foreach (var (code, name) in new[]
                 {
                     (DieselAccount, "مصروف سولار الحافلات"),
                     (CommissionAccount, "عمولات بتروآب")
                 })
        {
            if (await _db.Accounts.AnyAsync(a => a.Code == code, ct)) continue;
            _db.Accounts.Add(new Account
            {
                Code = code, Name = name, Type = "exp", Nature = "dr",
                IsActive = true, CreatedAtUtc = _clock.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<OperationResult<FuelLog>> AddAsync(Actor actor, int busId, string? date, decimal litres,
        decimal amount, decimal commission, int? odometerKm, string? note, int? supplierId, string? externalRef,
        CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<FuelLog>.Fail("تسجيل تعبئة من صلاحية المالك أو المحاسب.", "forbidden");
        if (litres <= 0) return OperationResult<FuelLog>.Fail("عدد اللترات يجب أن يكون أكبر من صفر.", "invalid_litres");
        if (amount <= 0) return OperationResult<FuelLog>.Fail("قيمة التعبئة يجب أن تكون أكبر من صفر.", "invalid_amount");
        if (commission < 0) return OperationResult<FuelLog>.Fail("العمولة لا تكون سالبة.", "invalid_commission");

        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<FuelLog>.Fail("الأتوبيس غير موجود.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<FuelLog>.Fail("هذا الأتوبيس يتبع مكتبًا آخر.", "forbidden");

        var d = (date ?? string.Empty).Trim();
        if (d.Length == 0) d = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        if (!DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var day))
            return OperationResult<FuelLog>.Fail("تاريخ التعبئة غير صحيح.", "invalid_date");

        await EnsureAccountsAsync(ct);

        var fill = new FuelLog
        {
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            Date = day,
            Litres = decimal.Round(litres, 2),
            Cost = decimal.Round(amount, 2),
            Commission = decimal.Round(commission, 2),
            SupplierId = supplierId,
            ExternalRef = string.IsNullOrWhiteSpace(externalRef) ? null : externalRef!.Trim(),
            OdometerKm = odometerKm,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedAtUtc = _clock.UtcNow,
            UserId = actor.UserId
        };
        _db.FuelLogs.Add(fill);
        await _db.SaveChangesAsync(ct);

        // القيد: مدين مصروف سولار (قيمة التعبئة) + مدين عمولات / دائن المورد بتروآب.
        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>
        {
            (DieselAccount, fill.Cost, 0m, $"تعبئة سولار — أتوبيس {bus.Number}" + (string.IsNullOrWhiteSpace(bus.CostCenter) ? "" : $" — مركز تكلفة {bus.CostCenter}")),
        };
        if (fill.Commission > 0) lines.Add((CommissionAccount, fill.Commission, 0m, $"عمولة بتروآب — أتوبيس {bus.Number}"));
        lines.Add((SupplierAccount, 0m, fill.Cost + fill.Commission, "بتروآب"));
        var entry = await _accounting.AddEntryAsync(actor, d,
            $"تعبئة سولار — أتوبيس {bus.Number} — {fill.Litres} لتر" + (string.IsNullOrWhiteSpace(bus.CostCenter) ? "" : $" — مركز التكلفة {bus.CostCenter}"),
            lines, bus.OfficeId, ct);
        if (!entry.Succeeded) return OperationResult<FuelLog>.Fail(entry.Error, entry.Code);

        _audit.Log(actor, "تعبئة سولار", "FuelLog", fill.Id.ToString(),
            $"أتوبيس {bus.Number} — {fill.Litres} لتر — {Fmt.Money(fill.Cost)}" + (fill.Commission > 0 ? $" — عمولة {Fmt.Money(fill.Commission)}" : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult<FuelLog>.Ok(fill);
    }
}
