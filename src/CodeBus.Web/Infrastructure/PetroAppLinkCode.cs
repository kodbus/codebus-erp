using CodeBus.Core.Services;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// رمز ربط الجلسة لمرة واحدة: يُعرض على صفحة بتروآب للمالك وحده، يتغيّر كل ساعة، ويُقبل مرة واحدة.
/// سبب وجوده: وكيل التجديد يستطيع فتح رابط (GET) ولا يستطيع POST، والرمز القصير العشوائي هو ما يمنع
/// أن يكون الرابط مفتوحًا لأي عابر. الرمز نفسه لا يكفي بلا رمز جلسة صالح أمام البوابة.
/// </summary>
public sealed class PetroAppLinkCode
{
    public const string CodeKey = "petroapp.linkCode";
    public const string IssuedKey = "petroapp.linkCodeIssuedAt";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public PetroAppLinkCode(SettingsService settings, IAppClock clock) { _settings = settings; _clock = clock; }

    /// <summary>الرمز الحالي؛ يُولَّد جديدًا إذا لم يوجد أو انتهت ساعته.</summary>
    public async Task<string> CurrentAsync(CancellationToken ct = default)
    {
        var all = await _settings.AllAsync(ct);
        var code = all.TryGetValue(CodeKey, out var c) ? c : null;
        var issuedRaw = all.TryGetValue(IssuedKey, out var i) ? i : null;
        if (!string.IsNullOrWhiteSpace(code) && DateTime.TryParse(issuedRaw, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var issued)
            && _clock.UtcNow - issued < Lifetime)
            return code!;
        return await RotateAsync(ct);
    }

    public async Task<string> RotateAsync(CancellationToken ct = default)
    {
        var code = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5)); // ١٠ خانات
        await _settings.SetAsync(CodeKey, code, ct);
        await _settings.SetAsync(IssuedKey, _clock.UtcNow.ToString("O"), ct);
        return code;
    }

    /// <summary>يستهلك الرمز: صحيح وغير منتهٍ ⇒ يُمسح فورًا ويُعاد true. غير ذلك false.</summary>
    public async Task<bool> TryConsumeAsync(string? given, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(given)) return false;
        var all = await _settings.AllAsync(ct);
        var code = all.TryGetValue(CodeKey, out var c) ? c : null;
        var issuedRaw = all.TryGetValue(IssuedKey, out var i) ? i : null;
        if (string.IsNullOrWhiteSpace(code)) return false;
        if (!string.Equals(code, given.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        if (!DateTime.TryParse(issuedRaw, null, System.Globalization.DateTimeStyles.RoundtripKind, out var issued)
            || _clock.UtcNow - issued >= Lifetime) return false;
        await _settings.DeleteAsync(CodeKey, ct);      // لمرة واحدة
        await _settings.DeleteAsync(IssuedKey, ct);
        return true;
    }
}
