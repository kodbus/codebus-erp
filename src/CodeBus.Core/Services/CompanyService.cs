using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الشركات (البند ١٠): شركة واحدة الآن. أي قيد جديد يُختم بالشركة الأساسية،
/// وإضافة شركة ثانية لا تغيّر أرقام الشركة الأولى لأن القوائم تُفلتر بالشركة.
/// </summary>
public sealed class CompanyService
{
    public const string BaseCode = "MAIN";
    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public CompanyService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    public const string ActiveCompanySetting = "active_company_id";

    public Task<List<Company>> ListAsync(CancellationToken ct = default)
        => _db.Set<Company>().AsNoTracking().OrderByDescending(c => c.IsBase).ThenBy(c => c.Code).ToListAsync(ct);

    public async Task<Company> EnsureBaseAsync(CancellationToken ct = default)
    {
        var rows = await _db.Set<Company>().ToListAsync(ct);
        var baseRow = rows.FirstOrDefault(c => c.IsBase);
        if (baseRow is not null) return baseRow;
        var name = await _settings.GetAsync(SettingsService.CompanyName, "الشركة", ct);
        baseRow = new Company { Code = BaseCode, Name = string.IsNullOrWhiteSpace(name) ? "الشركة" : name, IsBase = true, IsActive = true, CreatedAtUtc = _clock.UtcNow };
        _db.Add(baseRow);
        await _db.SaveChangesAsync(ct);
        return baseRow;
    }

    /// <summary>الشركة النشطة التي تُختم بها القيود الجديدة.</summary>
    public async Task<int> ActiveCompanyIdAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(ActiveCompanySetting, "", ct);
        if (int.TryParse(raw, out var id) && id > 0) return id;
        return (await EnsureBaseAsync(ct)).Id;
    }
}
