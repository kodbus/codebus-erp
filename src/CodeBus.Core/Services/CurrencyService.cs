using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// العملات (البند ٩): الجنيه المصري أساسي، ولا عملات أجنبية الآن.
/// القاعدة المقفولة: القيود والقوائم تُحسب بالعملة الأساسية فقط،
/// وإضافة أي عملة أخرى لا تغيّر أي رقم قائم.
/// </summary>
public sealed class CurrencyService
{
    public const string BaseCode = "EGP";
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public CurrencyService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public Task<List<Currency>> ListAsync(CancellationToken ct = default)
        => _db.Set<Currency>().AsNoTracking().OrderByDescending(c => c.IsBase).ThenBy(c => c.Code).ToListAsync(ct);

    /// <summary>يضمن وجود العملة الأساسية (جنيه مصري) مرة واحدة.</summary>
    public async Task<Currency> EnsureBaseAsync(CancellationToken ct = default)
    {
        var list = await _db.Set<Currency>().ToListAsync(ct);
        var baseRow = list.FirstOrDefault(c => c.IsBase);
        if (baseRow is not null) return baseRow;
        baseRow = new Currency
        {
            Code = BaseCode, Name = "جنيه مصري", IsBase = true, RateToBase = 1m,
            IsActive = true, CreatedAtUtc = _clock.UtcNow
        };
        _db.Add(baseRow);
        await _db.SaveChangesAsync(ct);
        return baseRow;
    }

    /// <summary>كل المبالغ في النظام بالعملة الأساسية — تحويل أي مبلغ إلى الأساسي.</summary>
    public static decimal ToBase(decimal amount, Currency currency)
        => currency.IsBase ? amount : decimal.Round(amount * currency.RateToBase, 2);
}
