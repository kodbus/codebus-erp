using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الضرائب (البند ٧): لا نسبة مفروضة من الكود. الشاشة تبدأ فارغة،
/// ولا تُحسب ضريبة على أي مستند حتى يفعّلها المالك لكل نوع مستند على حدة.
/// </summary>
public sealed class TaxService
{
    public const string TaxNumberKey = "tax_number";
    public static string ToggleKey(string docType) => "tax_enabled_" + docType;

    /// <summary>أنواع المستندات التي يمكن تفعيل الضريبة عليها.</summary>
    public static readonly (string Key, string Name)[] DocTypes =
    {
        ("ticket", "تذاكر"),
        ("shipment", "شحن"),
        ("invoice", "فواتير تجارية")
    };

    public sealed record Applied(decimal RatePercent, decimal TaxAmount, string AccountCode, string TaxName)
    {
        public bool HasTax => TaxAmount > 0.004m;
    }

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public TaxService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    public Task<List<TaxType>> ListAsync(CancellationToken ct = default)
        => _db.Set<TaxType>().AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct);

    public Task<string> TaxNumberAsync(CancellationToken ct = default)
        => _settings.GetAsync(TaxNumberKey, "", ct);

    public async Task<bool> EnabledForAsync(string docType, CancellationToken ct = default)
        => (await _settings.GetAsync(ToggleKey(docType), "0", ct)) == "1";

    public async Task<OperationResult<int>> SaveAsync(Actor actor, string name, decimal ratePercent, string accountCode, bool isActive, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return OperationResult<int>.Fail("اسم الضريبة مطلوب.", "invalid_name");
        if (ratePercent < 0 || ratePercent > 100) return OperationResult<int>.Fail("النسبة بين ٠ و١٠٠.", "invalid_rate");
        if (string.IsNullOrWhiteSpace(accountCode)) return OperationResult<int>.Fail("حساب الضريبة مطلوب.", "invalid_account");
        var row = await _db.Set<TaxType>().FirstOrDefaultAsync(t => t.Name == name.Trim(), ct);
        if (row is null)
        {
            row = new TaxType { Name = name.Trim(), RatePercent = ratePercent, AccountCode = accountCode.Trim(), IsActive = isActive, CreatedAtUtc = _clock.UtcNow };
            _db.Add(row);
        }
        else
        {
            row.RatePercent = ratePercent;
            row.AccountCode = accountCode.Trim();
            row.IsActive = isActive;
        }
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(row.Id);
    }

    public async Task SetEnabledAsync(string docType, bool enabled, CancellationToken ct = default)
        => await _settings.SetAsync(ToggleKey(docType), enabled ? "1" : "0", ct);

    public async Task SetTaxNumberAsync(string? number, CancellationToken ct = default)
        => await _settings.SetAsync(TaxNumberKey, (number ?? "").Trim(), ct);

    /// <summary>
    /// الضريبة المستحقة على مبلغ **شامل الضريبة** لنوع مستند: صفر إن لم يُفعّل النوع
    /// أو لم يوجد نوع ضريبة مفعّل. المبلغ يُقسَّم: إيراد + ضريبة، ولا يتضخم الإيراد.
    /// </summary>
    public async Task<Applied> ApplyAsync(string docType, decimal grossAmount, CancellationToken ct = default)
    {
        if (grossAmount <= 0) return new Applied(0m, 0m, "", "");
        if (!await EnabledForAsync(docType, ct)) return new Applied(0m, 0m, "", "");
        var tax = await _db.Set<TaxType>().AsNoTracking()
            .Where(t => t.IsActive && t.RatePercent > 0)
            .OrderBy(t => t.Id).FirstOrDefaultAsync(ct);
        if (tax is null) return new Applied(0m, 0m, "", "");
        var amount = decimal.Round(grossAmount * tax.RatePercent / (100m + tax.RatePercent), 2);
        if (amount <= 0.004m) return new Applied(0m, 0m, "", "");
        return new Applied(tax.RatePercent, amount, tax.AccountCode, tax.Name);
    }
}
