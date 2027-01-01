using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الأصول الثابتة والإهلاك (البند ٨): قسط ثابت شهري = التكلفة × النسبة ÷ ١٢.
/// النسب تأتي من الإعدادات (يمكن تغييرها بلا مبرمج)، والإهلاك يبدأ من شهر تسجيل الأصل،
/// والمجمع لا يتجاوز التكلفة أبدًا. القيد: مدين «مصروف إهلاك» / دائن «مجمع الإهلاك».
/// </summary>
public sealed class FixedAssetService
{
    public const string ExpenseAccount = "5100";   // مصروف إهلاك
    public const string AccumulatedAccount = "1290"; // مجمع إهلاك الأصول
    public const string SourceType = "depreciation";

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public FixedAssetService(CodeBusDbContext db, SettingsService settings, AuditService audit, IAppClock clock)
    {
        _db = db; _settings = settings; _audit = audit; _clock = clock;
    }

    public static string RateKey(string category) => "depreciation_rate_" + category;

    /// <summary>نسبة الإهلاك السنوية لكل نوع: من الإعدادات، وإن لم تُضبط فالنسبة الافتراضية.</summary>
    public async Task<decimal> RateAsync(string category, CancellationToken ct = default)
    {
        var fallback = FixedAssetCategories.All.FirstOrDefault(c => c.Key == category).DefaultRatePercent;
        if (fallback == 0) fallback = 20;
        var raw = await _settings.GetAsync(RateKey(category), fallback.ToString(), ct);
        return decimal.TryParse(raw, out var v) && v >= 0 && v <= 100 ? v : fallback;
    }

    /// <summary>القسط الشهري لأصل: التكلفة × النسبة ÷ ١٢، بلا تجاوز المتبقي من التكلفة.</summary>
    public static decimal MonthlyAmount(decimal cost, decimal annualRatePercent)
        => decimal.Round(cost * annualRatePercent / 100m / 12m, 2);

    /// <summary>ما يستحقه أصل عن شهر معيّن (yyyy-MM) — صفر لو سبق تسجيله أو استنفد تكلفته.</summary>
    public static decimal DueForMonth(FixedAsset asset, decimal annualRatePercent, string month)
    {
        var registered = asset.RegisteredAtUtc.Year + "-" + asset.RegisteredAtUtc.Month.ToString("00");
        if (string.CompareOrdinal(month, registered) < 0) return 0m;
        if (asset.LastDepreciatedMonth is { Length: 7 } last && string.CompareOrdinal(month, last) <= 0) return 0m;
        var remaining = decimal.Round(asset.Cost - asset.AccumulatedDepreciation, 2);
        if (remaining <= 0.004m) return 0m;
        var monthly = MonthlyAmount(asset.Cost, annualRatePercent);
        return monthly >= remaining ? remaining : monthly;
    }

    public Task<List<FixedAsset>> ListAsync(CancellationToken ct = default)
        => _db.Set<FixedAsset>().AsNoTracking().OrderBy(a => a.Category).ThenBy(a => a.Name).ToListAsync(ct);

    /// <summary>يرحّل إهلاك شهر واحد لكل الأصول المستحقة. لا يُرحَّل شهر مرتين.</summary>
    public async Task<OperationResult<int>> PostMonthAsync(Actor actor, string month, CancellationToken ct = default)
    {
        if (month.Length != 7) return OperationResult<int>.Fail("صيغة الشهر يجب أن تكون yyyy-MM.", "invalid_month");
        var assets = await _db.Set<FixedAsset>().Where(a => a.IsActive).ToListAsync(ct);
        var posted = 0;
        foreach (var asset in assets)
        {
            var rate = await RateAsync(asset.Category, ct);
            var amount = DueForMonth(asset, rate, month);
            if (amount <= 0.004m) continue;
            var entry = new JournalEntry
            {
                EntryDate = month + "-01",
                CreatedAtUtc = _clock.UtcNow,
                Memo = $"إهلاك {month} — {asset.Name}",
                SourceType = SourceType,
                SourceId = asset.Id + ":" + month,
                OfficeId = asset.OfficeId,
                CreatedBy = actor.UserName,
                Reference = $"JE-DEP-{asset.Id}-{month}"
            };
            entry.Lines.Add(new JournalLine { AccountCode = ExpenseAccount, Debit = amount, Credit = 0m, Memo = "مصروف إهلاك" });
            entry.Lines.Add(new JournalLine { AccountCode = AccumulatedAccount, Debit = 0m, Credit = amount, Memo = "مجمع إهلاك" });
            _db.JournalEntries.Add(entry);
            asset.AccumulatedDepreciation = decimal.Round(asset.AccumulatedDepreciation + amount, 2);
            asset.LastDepreciatedMonth = month;
            posted++;
        }
        if (posted == 0) return OperationResult<int>.Ok(0);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إهلاك شهري", "FixedAsset", month, $"رُحّل إهلاك {posted} أصلًا عن {month}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(posted);
    }
}
