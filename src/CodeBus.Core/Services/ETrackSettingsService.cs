using CodeBus.Core.Data;
using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>إعدادات ربط eTrack — كلمة المرور تُحفظ مشفّرة على الخادم ولا تُعرض في أي شاشة.</summary>
public class ETrackSettingsService
{
    public const string KeyEnabled = "tracking.etrack.enabled";
    public const string KeyAccount = "tracking.etrack.account";
    public const string KeyCustomer = "tracking.etrack.customerId";
    public const string KeyPassword = "tracking.etrack.password";      // مشفّرة
    public const string KeyToken = "tracking.etrack.token";            // مشفّر
    public const string KeyTokenExpiry = "tracking.etrack.tokenExpiry";
    public const string KeyPollMinutes = "tracking.etrack.pollMinutes";
    public const string KeyOilThreshold = "tracking.etrack.oilThresholdKm";
    public const string KeyLastSync = "tracking.etrack.lastSync";
    public const string KeyLastError = "tracking.etrack.lastError";
    public const string KeyPauseUntil = "tracking.etrack.pauseUntil";
    public const string KeyLastDiag = "tracking.etrack.lastDiag";
    public const string KeyManualToken = "tracking.etrack.manualToken";            // مشفّر — يُدخله المالك من المتصفح
    public const string KeyManualTokenAt = "tracking.etrack.manualTokenAt";
    public const string KeyInternalToken = "tracking.etrack.internalToken";        // مشفّر
    public const string KeyInternalTokenExpiry = "tracking.etrack.internalTokenExpiry";

    private readonly SettingsService _settings;
    private readonly ISecretBox _box;

    public ETrackSettingsService(SettingsService settings, ISecretBox box)
    {
        _settings = settings;
        _box = box;
    }

    public async Task<ETrackConfig> GetAsync(CancellationToken ct = default)
    {
        return new ETrackConfig(
            Enabled: (await _settings.GetAsync(KeyEnabled, "0", ct)) == "1",
            Account: await _settings.GetAsync(KeyAccount, "", ct),
            CustomerId: await _settings.GetAsync(KeyCustomer, "", ct),
            HasPassword: (await _settings.GetAsync(KeyPassword, "", ct)).Length > 0,
            PollMinutes: int.TryParse(await _settings.GetAsync(KeyPollMinutes, "5", ct), out var p) ? Math.Clamp(p, 1, 60) : 5,
            OilThresholdKm: int.TryParse(await _settings.GetAsync(KeyOilThreshold, "10000", ct), out var o) ? Math.Clamp(o, 500, 100000) : 10000,
            LastSyncUtc: DateTime.TryParse(await _settings.GetAsync(KeyLastSync, "", ct), out var l) ? l.ToUniversalTime() : null,
            LastError: await _settings.GetAsync(KeyLastError, "", ct),
            PausedUntilUtc: DateTime.TryParse(await _settings.GetAsync(KeyPauseUntil, "", ct), out var pu) ? pu.ToUniversalTime() : null,
            LastDiag: await _settings.GetAsync(KeyLastDiag, "", ct),
            HasManualToken: (await _settings.GetAsync(KeyManualToken, "", ct)).Length > 0,
            ManualTokenAtUtc: DateTime.TryParse(await _settings.GetAsync(KeyManualTokenAt, "", ct), out var mt) ? mt.ToUniversalTime() : null);
    }

    public async Task SaveAsync(bool enabled, string account, string customerId, int pollMinutes, int oilThresholdKm, CancellationToken ct = default)
    {
        await _settings.SetAsync(KeyEnabled, enabled ? "1" : "0", ct);
        await _settings.SetAsync(KeyAccount, account.Trim(), ct);
        await _settings.SetAsync(KeyCustomer, customerId.Trim(), ct);
        await _settings.SetAsync(KeyPollMinutes, Math.Clamp(pollMinutes, 1, 60).ToString(), ct);
        await _settings.SetAsync(KeyOilThreshold, Math.Clamp(oilThresholdKm, 500, 100000).ToString(), ct);
    }

    /// <summary>توكن جاهز يُدخله المالك من متصفحه — يُستخدم بدل الدخول كله، ويُخزَّن مشفّرًا.</summary>
    public async Task SetManualTokenAsync(string token, CancellationToken ct = default)
    {
        await _settings.SetAsync(KeyManualToken, _box.Protect(token.Trim()), ct);
        await _settings.SetAsync(KeyManualTokenAt, DateTime.UtcNow.ToString("o"), ct);
    }

    /// <summary>يمحو المفتاح اليدوي (أمر المالك ٣٠ ديسمبر: التجديد التلقائي بلا تدخّل).</summary>
    public async Task ClearManualTokenAsync(CancellationToken ct = default)
    {
        await _settings.SetAsync(KeyManualToken, "", ct);
        await _settings.SetAsync(KeyManualTokenAt, "", ct);
    }

    internal async Task<string?> GetManualTokenAsync(CancellationToken ct = default)
    {
        var cipher = await _settings.GetAsync(KeyManualToken, "", ct);
        return cipher.Length == 0 ? null : _box.Unprotect(cipher);
    }

    /// <summary>يحفظ كلمة المرور مشفّرة. لا يوجد أي مسار يُعيدها نصًّا لأي شاشة.</summary>
    public async Task SetPasswordAsync(string plain, CancellationToken ct = default)
    {
        await _settings.SetAsync(KeyPassword, _box.Protect(plain), ct);
        await _settings.SetAsync(KeyToken, "", ct);
        await _settings.SetAsync(KeyTokenExpiry, "", ct);
    }

    /// <summary>للاستخدام الداخلي في المزامنة فقط (توقيع التوكن).</summary>
    internal async Task<string?> GetPasswordAsync(CancellationToken ct = default)
    {
        var cipher = await _settings.GetAsync(KeyPassword, "", ct);
        return cipher.Length == 0 ? null : _box.Unprotect(cipher);
    }

    internal async Task<(string? Token, DateTime? Expiry)> GetTokenAsync(CancellationToken ct = default)
    {
        var cipher = await _settings.GetAsync(KeyToken, "", ct);
        var token = cipher.Length == 0 ? null : _box.Unprotect(cipher);
        var exp = DateTime.TryParse(await _settings.GetAsync(KeyTokenExpiry, "", ct), out var e) ? e.ToUniversalTime() : (DateTime?)null;
        return (token, exp);
    }

    internal async Task<(string? Token, DateTime? Expiry)> GetInternalTokenAsync(CancellationToken ct = default)
    {
        var cipher = await _settings.GetAsync(KeyInternalToken, "", ct);
        var token = cipher.Length == 0 ? null : _box.Unprotect(cipher);
        var exp = DateTime.TryParse(await _settings.GetAsync(KeyInternalTokenExpiry, "", ct), out var e) ? e.ToUniversalTime() : (DateTime?)null;
        return (token, exp);
    }

    internal async Task SaveInternalTokenAsync(string token, DateTime expiryUtc, CancellationToken ct = default)
    {
        await _settings.SetAsync(KeyInternalToken, _box.Protect(token), ct);
        await _settings.SetAsync(KeyInternalTokenExpiry, expiryUtc.ToString("o"), ct);
    }

    internal async Task SaveTokenAsync(string token, DateTime expiryUtc, CancellationToken ct = default)
    {
        await _settings.SetAsync(KeyToken, _box.Protect(token), ct);
        await _settings.SetAsync(KeyTokenExpiry, expiryUtc.ToString("o"), ct);
    }

    public async Task SetDiagAsync(string diag, CancellationToken ct = default)
        => await _settings.SetAsync(KeyLastDiag, diag ?? "", ct);

    /// <summary>تهدئة بعد خطأ صلاحية: لا نحاول كل دورة (كل ٥ دقائق) بلا داعٍ.</summary>
    internal async Task PauseAsync(TimeSpan span, CancellationToken ct = default)
        => await _settings.SetAsync(KeyPauseUntil, DateTime.UtcNow.Add(span).ToString("o"), ct);

    /// <summary>مسح التهدئة — يفعله زر «مزامنة الآن» لأن المالك قد يعرف أن العائق زال.</summary>
    public async Task ClearPauseAsync(CancellationToken ct = default)
        => await _settings.SetAsync(KeyPauseUntil, "", ct);

    internal async Task MarkSyncAsync(DateTime? atUtc, string? error, CancellationToken ct = default)
    {
        if (atUtc is not null) await _settings.SetAsync(KeyLastSync, atUtc.Value.ToString("o"), ct);
        await _settings.SetAsync(KeyLastError, error ?? "", ct);
    }
}

public record ETrackConfig(bool Enabled, string Account, string CustomerId, bool HasPassword,
    int PollMinutes, int OilThresholdKm, DateTime? LastSyncUtc, string LastError, DateTime? PausedUntilUtc = null,
    bool HasManualToken = false, DateTime? ManualTokenAtUtc = null, string LastDiag = "")
{
    /// <summary>موقوف مؤقتًا بعد خطأ صلاحية — لا محاولة اتصال حتى ينتهي.</summary>
    public bool Paused => PausedUntilUtc is not null && PausedUntilUtc.Value > DateTime.UtcNow;
}
