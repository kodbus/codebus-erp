using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// إعدادات التراخيص (البند ٢٥): أنواع التراخيص المتابَعة ومدد التنبيه قبل انتهائها،
/// وتُستخدم في تنبيه «تراخيص تنتهي قريبًا» على شاشة مستندات الأسطول.
/// </summary>
public sealed class LicenceSettingsService
{
    public static readonly string[] DefaultTypes = { "رخصة حافلة", "رخصة قيادة", "خط سير" };
    public const int DefaultAlertDays = 30;

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public LicenceSettingsService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    public sealed record Settings(IReadOnlyList<string> Types, int AlertDays);

    public async Task<Settings> GetAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync("fleet.licenceTypes", string.Empty, ct);
        var days = int.TryParse(await _settings.GetAsync("fleet.licenceAlertDays", DefaultAlertDays.ToString(), ct), out var d)
            ? d : DefaultAlertDays;
        var types = ParseTypes(raw);
        if (types.Count == 0) types = DefaultTypes.ToList();
        if (days < 1 || days > 365) days = DefaultAlertDays;
        return new Settings(types, days);
    }

    public static List<string> ParseTypes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        try
        {
            var arr = System.Text.Json.JsonSerializer.Deserialize<List<string>>(raw!);
            return (arr ?? new List<string>())
                .Select(x => (x ?? string.Empty).Trim())
                .Where(x => x.Length > 0)
                .Distinct()
                .ToList();
        }
        catch
        {
            // نص حر مفصول بفواصل أو أسطر (شاشة الإعدادات) — يُقبل أيضًا.
            return raw!.Split(new[] { ',', '،', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        }
    }

    public async Task<OperationResult<Settings>> SetAsync(Actor actor, string? typesRaw, int alertDays, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Settings>.Fail("إعدادات التراخيص من صلاحية إدارة الأسطول.", "forbidden");
        var types = ParseTypes(typesRaw);
        if (types.Count == 0) types = DefaultTypes.ToList();
        if (alertDays < 1 || alertDays > 365)
            return OperationResult<Settings>.Fail("مدة التنبيه بين يوم و٣٦٥ يومًا.", "invalid_days");
        await _settings.SetAsync("fleet.licenceTypes", System.Text.Json.JsonSerializer.Serialize(types), ct);
        await _settings.SetAsync("fleet.licenceAlertDays", alertDays.ToString(), ct);
        return OperationResult<Settings>.Ok(new Settings(types, alertDays));
    }

    /// <summary>التراخيص (حسب الأنواع المختارة) التي تنتهي داخل مدة التنبيه أو انتهت بالفعل.</summary>
    public async Task<List<FleetDocument>> ExpiringAsync(Actor actor, CancellationToken ct = default)
    {
        var cfg = await GetAsync(ct);
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var limit = today.AddDays(cfg.AlertDays);
        var q = _db.FleetDocuments.AsNoTracking()
            .Where(d => d.ExpiresAt != null && cfg.Types.Contains(d.Kind));
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(d => d.OfficeId == oid);
        var rows = await q.ToListAsync(ct);
        return rows.Where(d => d.ExpiresAt!.Value.Date <= limit)
            .OrderBy(d => d.ExpiresAt).ToList();
    }
}
