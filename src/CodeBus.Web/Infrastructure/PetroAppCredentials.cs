using CodeBus.Core.Services;
using Microsoft.AspNetCore.DataProtection;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// بيانات دخول بوابة بتروآب: تُخزَّن **مشفَّرة** في الإعدادات (DataProtection بمفاتيح على القرص)،
/// ولا تُعرض في أي شاشة أو تصدير أو سجل — الشاشة تُظهر مقنّعة فقط، والمالك وحده يقرأها/يغيّرها.
/// </summary>
public sealed class PetroAppCredentials
{
    public const string UserKey = "petroapp.user";
    public const string PassKey = "petroapp.pass";
    public const string ApiKeyKey = "petroapp.apikey";
    public const string CookieKey = "petroapp.cookies";
    public const string TokenKey = "petroapp.token";
    public const string FingerprintKey = "petroapp.fingerprint";

    private readonly SettingsService _settings;
    private readonly IDataProtector _protector;

    public PetroAppCredentials(SettingsService settings, IDataProtectionProvider provider)
    {
        _settings = settings;
        _protector = provider.CreateProtector("codebus.petroapp.v1");
    }

    public string Protect(string plain) => string.IsNullOrEmpty(plain) ? string.Empty : _protector.Protect(plain);

    public string? Unprotect(string? cipher)
    {
        if (string.IsNullOrWhiteSpace(cipher)) return null;
        try { return _protector.Unprotect(cipher); } catch { return null; }
    }

    public async Task<(string? User, string? Pass, string? ApiKey, string? Cookies)> GetAsync(CancellationToken ct = default)
    {
        var all = await _settings.AllAsync(ct);
        string? Get(string k) => all.TryGetValue(k, out var v) ? Unprotect(v) : null;
        return (Get(UserKey), Get(PassKey), Get(ApiKeyKey), Get(CookieKey));
    }

    /// <summary>الجلسة كاملة كما تحتاجها البوابة: رمز Bearer + بصمة الجهاز + كوكيز الجلسة.</summary>
    public sealed record Session(string? Token, string? Fingerprint, string? Cookies, string? ApiKey, string? User, string? Pass)
    {
        public bool HasToken => !string.IsNullOrWhiteSpace(Token);
        public bool HasFingerprint => !string.IsNullOrWhiteSpace(Fingerprint);
        public bool HasCookies => !string.IsNullOrWhiteSpace(Cookies);
        public bool Ready => HasToken;
    }

    public async Task<Session> GetSessionAsync(CancellationToken ct = default)
    {
        var (user, pass, apiKey, cookies) = await GetAsync(ct);
        var all = await _settings.AllAsync(ct);
        string? Get(string k) => all.TryGetValue(k, out var v) ? Unprotect(v) : null;
        return new Session(Get(TokenKey), Get(FingerprintKey), cookies, apiKey, user, pass);
    }

    /// <summary>يدفعها المشرف من المسار الإداري بمفتاح الدفع — لا شاشة ولا لصق عند المالك.</summary>
    public async Task SaveSessionAsync(string? token, string? fingerprint, string? cookies, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(token)) await _settings.SetAsync(TokenKey, Protect(token.Trim()), ct);
        if (!string.IsNullOrWhiteSpace(fingerprint)) await _settings.SetAsync(FingerprintKey, Protect(fingerprint.Trim()), ct);
        if (!string.IsNullOrWhiteSpace(cookies)) await _settings.SetAsync(CookieKey, Protect(cookies.Trim()), ct);
    }

    /// <summary>مسح أسرار الجلسة (الرمز والبصمة) — تُمسح عند 401 أو انتهاء الصلاحية فلا تبقى في القاعدة.</summary>
    public async Task ClearSessionAsync(CancellationToken ct = default)
    {
        await _settings.DeleteAsync(TokenKey, ct);
        await _settings.DeleteAsync(FingerprintKey, ct);
    }

    public async Task SaveAsync(string? user, string? pass, string? apiKey, string? cookies, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(user)) await _settings.SetAsync(UserKey, Protect(user.Trim()), ct);
        if (!string.IsNullOrWhiteSpace(pass)) await _settings.SetAsync(PassKey, Protect(pass), ct);
        if (!string.IsNullOrWhiteSpace(apiKey)) await _settings.SetAsync(ApiKeyKey, Protect(apiKey.Trim()), ct);
        if (!string.IsNullOrWhiteSpace(cookies)) await _settings.SetAsync(CookieKey, Protect(cookies.Trim()), ct);
    }

    /// <summary>مقنَّع للعرض: أول حرفين فقط، والباقي نجوم. لا يكشف الطول الحقيقي.</summary>
    public static string Mask(string? secret)
        => string.IsNullOrWhiteSpace(secret) ? "— لم يُضبط —"
           : secret.Length <= 2 ? "**" : secret[..2] + new string('•', Math.Min(8, Math.Max(3, secret.Length - 2)));
}
