using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// موازنة التراخيص ومقارنة المصروف الفعلي بالمخطط (البند ٢٤): مبلغ مخطط لكل سنة يُحفظ في الإعدادات،
/// والفعلي مجموع مصروفات فئة «تراخيص» غير الملغاة داخل السنة.
/// </summary>
public sealed class LicenceBudgetService
{
    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;

    public LicenceBudgetService(CodeBusDbContext db, SettingsService settings)
    {
        _db = db; _settings = settings;
    }

    public sealed record Budget(int Year, decimal Planned, decimal Actual, int ExpensesCount)
    {
        public decimal Remaining => decimal.Round(Planned - Actual, 2);
        public int Percent => Planned <= 0 ? 0 : (int)Math.Round(Actual * 100m / Planned, MidpointRounding.AwayFromZero);
    }

    public static string Key(int year) => $"fleet.licenceBudget.{year}";

    public async Task<Budget> GetAsync(Actor actor, int year, CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(Key(year), "0", ct);
        var planned = decimal.TryParse(raw, out var p) ? p : 0m;

        var from = Fmt.FromCairo(new DateTime(year, 1, 1));
        var to = Fmt.FromCairo(new DateTime(year + 1, 1, 1));
        var q = _db.Expenses.AsNoTracking()
            .Where(e => e.Category == "تراخيص" && e.ReversedAtUtc == null && e.OccurredAtUtc >= from && e.OccurredAtUtc < to);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(e => e.OfficeId == oid);
        var rows = await q.Select(e => e.Amount).ToListAsync(ct);
        return new Budget(year, decimal.Round(planned, 2), decimal.Round(rows.Sum(), 2), rows.Count);
    }

    public async Task<OperationResult<Budget>> SetAsync(Actor actor, int year, decimal planned, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Budget>.Fail("تحديد موازنة التراخيص من صلاحية إدارة الأسطول.", "forbidden");
        if (year < 2000 || year > 2100) return OperationResult<Budget>.Fail("سنة غير صحيحة.", "invalid_year");
        if (planned < 0) return OperationResult<Budget>.Fail("المبلغ المخطط لا يكون سالبًا.", "invalid_amount");
        await _settings.SetAsync(Key(year), decimal.Round(planned, 2).ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        return OperationResult<Budget>.Ok(await GetAsync(actor, year, ct));
    }
}
