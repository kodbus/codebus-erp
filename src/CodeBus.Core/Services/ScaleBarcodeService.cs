using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// باركود الميزان (البند ٤٦): صيغة الميزان غير معروفة عندنا، فكل شيء إعداد يضبطه المالك:
/// الطول الكلي · البادئة · عدد أرقام كود الصنف (PLU) · عدد أرقام القيمة · هل القيمة وزن أم سعر · خانة التحقّق.
/// **معطّل افتراضيًا**: لا يُقرأ ولا يُبنى باركود ميزان حتى يُفعّله المالك ويضبط صيغته.
/// </summary>
public sealed class ScaleBarcodeService
{
    public const string EnabledKey = "scale_barcode_enabled";
    public const string TotalLengthKey = "scale_barcode_total_length";
    public const string PrefixKey = "scale_barcode_prefix";
    public const string PluDigitsKey = "scale_barcode_plu_digits";
    public const string ValueDigitsKey = "scale_barcode_value_digits";
    public const string ValueKindKey = "scale_barcode_value_kind";
    public const string CheckDigitKey = "scale_barcode_check_digit";

    public sealed record Config(bool Enabled, int TotalLength, string Prefix, int PluDigits, int ValueDigits, string ValueKind, bool CheckDigit);

    public sealed record Parsed(string Plu, decimal Value, bool IsWeight);

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;

    public ScaleBarcodeService(CodeBusDbContext db, SettingsService settings)
    {
        _db = db; _settings = settings;
    }

    public async Task<Config> ConfigAsync(CancellationToken ct = default)
    {
        var enabled = (await _settings.GetAsync(EnabledKey, "0", ct)) == "1";
        var total = int.TryParse(await _settings.GetAsync(TotalLengthKey, "13", ct), out var t) && t >= 6 && t <= 24 ? t : 13;
        var prefix = (await _settings.GetAsync(PrefixKey, "", ct)).Trim();
        var plu = int.TryParse(await _settings.GetAsync(PluDigitsKey, "5", ct), out var p) && p >= 1 && p <= 10 ? p : 5;
        var val = int.TryParse(await _settings.GetAsync(ValueDigitsKey, "5", ct), out var v) && v >= 1 && v <= 10 ? v : 5;
        var kind = (await _settings.GetAsync(ValueKindKey, "weight", ct)).Trim() == "price" ? "price" : "weight";
        var check = (await _settings.GetAsync(CheckDigitKey, "0", ct)) == "1";
        return new Config(enabled, total, prefix, plu, val, kind, check);
    }

    public async Task SaveAsync(bool enabled, int totalLength, string? prefix, int pluDigits, int valueDigits, string? valueKind, bool checkDigit, CancellationToken ct = default)
    {
        await _settings.SetAsync(EnabledKey, enabled ? "1" : "0", ct);
        await _settings.SetAsync(TotalLengthKey, totalLength.ToString(), ct);
        await _settings.SetAsync(PrefixKey, (prefix ?? "").Trim(), ct);
        await _settings.SetAsync(PluDigitsKey, pluDigits.ToString(), ct);
        await _settings.SetAsync(ValueDigitsKey, valueDigits.ToString(), ct);
        await _settings.SetAsync(ValueKindKey, valueKind == "price" ? "price" : "weight", ct);
        await _settings.SetAsync(CheckDigitKey, checkDigit ? "1" : "0", ct);
    }

    /// <summary>يفكّ باركود ميزان حسب الإعدادات. يُرجع null إذا كان معطّلًا أو لا يطابق الصيغة.</summary>
    public async Task<Parsed?> ParseAsync(string? barcode, CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct);
        if (!cfg.Enabled) return null;
        var raw = (barcode ?? string.Empty).Trim();
        if (raw.Length == 0) return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length != cfg.TotalLength) return null;
        if (cfg.Prefix.Length > 0 && !digits.StartsWith(cfg.Prefix, StringComparison.Ordinal)) return null;

        var body = digits.Substring(cfg.Prefix.Length);
        if (cfg.CheckDigit) body = body.Substring(0, Math.Max(0, body.Length - 1));
        if (body.Length < cfg.PluDigits + cfg.ValueDigits) return null;

        var plu = body.Substring(0, cfg.PluDigits);
        var valueRaw = body.Substring(cfg.PluDigits, cfg.ValueDigits);
        if (!int.TryParse(valueRaw, out var valueInt)) return null;
        // الوزن بالجرام ⇒ كيلوجرام، والسعر بالقروش ⇒ جنيه.
        var value = cfg.ValueKind == "price" ? valueInt / 100m : valueInt / 1000m;
        return new Parsed(plu, value, cfg.ValueKind != "price");
    }

    /// <summary>يبني باركود ميزان لصنف حسب الإعدادات (يُستخدم لطباعة ملصق).</summary>
    public async Task<string?> BuildAsync(string plu, decimal value, CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct);
        if (!cfg.Enabled) return null;
        var pluDigits = new string(plu.Where(char.IsDigit).ToArray()).PadLeft(cfg.PluDigits, '0');
        if (pluDigits.Length > cfg.PluDigits) pluDigits = pluDigits.Substring(pluDigits.Length - cfg.PluDigits);
        var valueInt = cfg.ValueKind == "price" ? (int)Math.Round(value * 100m) : (int)Math.Round(value * 1000m);
        var valueDigits = valueInt.ToString().PadLeft(cfg.ValueDigits, '0');
        if (valueDigits.Length > cfg.ValueDigits) valueDigits = valueDigits.Substring(valueDigits.Length - cfg.ValueDigits);
        var body = cfg.Prefix + pluDigits + valueDigits;
        if (cfg.CheckDigit) body += CheckDigitFor(body);
        if (body.Length < cfg.TotalLength) body = body.PadRight(cfg.TotalLength, '0');
        return body;
    }

    /// <summary>خانة تحقّق بمعيار EAN (مجموع أوزان ٣/١) — تُستخدم فقط إن فعّلها المالك.</summary>
    public static string CheckDigitFor(string digits)
    {
        var sum = 0;
        var pos = 0;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            sum += pos % 2 == 0 ? d * 3 : d;
            pos++;
        }
        var check = (10 - (sum % 10)) % 10;
        return check.ToString();
    }
}
