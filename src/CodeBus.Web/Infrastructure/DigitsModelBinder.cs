using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// إصلاح ١ يناير ٢٠٢٧: خانة رقم تُكتب بالأرقام العربية (٠١٢٣٤٥٦٧٨٩) أو الفارسية (۰۱۲۳۴۵۶۷۸۹)
/// كان الخادم يقرأها كـ«لا قيمة» (فشل التحويل)، فيُسقط الحقل بصمت ويقول «لا تغيير — لم يُعدَّل أي حقل».
/// هذا المُبدِّل يبدّل الأرقام إلى اللاتينية قبل القراءة، لكل حقول الأرقام في البرنامج.
/// لا يمسّ أي قاعدة عمل ولا أي شكل أو تصميم: يغيّر قراءة الرقم فقط.
/// </summary>
public static class ArabicDigits
{
    /// <summary>يبدّل ٠-٩ (U+0660..U+0669) و۰-۹ (U+06F0..U+06F9) إلى 0-9، ويحوّل الفاصلة العربية ٫ إلى نقطة.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? "";
        var chars = value.ToCharArray();
        var changed = false;
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c >= '\u0660' && c <= '\u0669') { chars[i] = (char)('0' + (c - '\u0660')); changed = true; }
            else if (c >= '\u06F0' && c <= '\u06F9') { chars[i] = (char)('0' + (c - '\u06F0')); changed = true; }
            else if (c == '\u066B') { chars[i] = '.'; changed = true; } // الفاصلة العشرية العربية
            else if (c == '\u066C') { chars[i] = ','; changed = true; } // فاصل الآلاف العربي
        }
        return changed ? new string(chars) : value;
    }
}

/// <summary>يغلّف قارئ القيم بحيث يعيد الرقم بعد تبديل الأرقام العربية، لخانة واحدة فقط.</summary>
internal sealed class DigitsValueProvider : IValueProvider
{
    private readonly IValueProvider _inner;
    private readonly string _key;
    private readonly ValueProviderResult _override;

    public DigitsValueProvider(IValueProvider inner, string key, ValueProviderResult @override)
    {
        _inner = inner;
        _key = key;
        _override = @override;
    }

    public bool ContainsPrefix(string prefix) => _inner.ContainsPrefix(prefix);
    public ValueProviderResult GetValue(string key) =>
        string.Equals(key, _key, StringComparison.OrdinalIgnoreCase) ? _override : _inner.GetValue(key);
}

/// <summary>يقرأ الأرقام بعد تبديل الأرقام العربية، ويحوّلها إلى نوع الحقل نفسه.</summary>
internal sealed class DigitsModelBinder : IModelBinder
{
    private readonly Type _type;

    public DigitsModelBinder(Type type) => _type = type;

    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        var result = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (result == ValueProviderResult.None)
        {
            bindingContext.Result = ModelBindingResult.Failed();
            return Task.CompletedTask;
        }

        var raw = result.FirstValue;
        var normalized = ArabicDigits.Normalize(raw);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            // خانة فارغة: نوع قابل للعدم يقبل «لا قيمة»، وغيره خطأ كالمعتاد.
            if (Nullable.GetUnderlyingType(_type) is not null || !_type.IsValueType)
                bindingContext.Result = ModelBindingResult.Success(null);
            else
            {
                bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, "قيمة مطلوبة.");
                bindingContext.Result = ModelBindingResult.Failed();
            }
            return Task.CompletedTask;
        }

        try
        {
            var value = Convert.ChangeType(normalized.Trim(), Nullable.GetUnderlyingType(_type) ?? _type,
                CultureInfo.InvariantCulture);
            bindingContext.Result = ModelBindingResult.Success(value);
        }
        catch (Exception)
        {
            bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, "قيمة غير صحيحة.");
            bindingContext.Result = ModelBindingResult.Failed();
        }

        return Task.CompletedTask;
    }
}

/// <summary>يسجّل المُبدِّل لأرقام النماذج فقط (int/long/short/decimal/double/float وأنواعها القابلة للعدم).</summary>
public sealed class DigitsModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        var type = Nullable.GetUnderlyingType(context.Metadata.ModelType) ?? context.Metadata.ModelType;
        if (type != typeof(int) && type != typeof(long) && type != typeof(short)
            && type != typeof(decimal) && type != typeof(double) && type != typeof(float))
            return null;

        return new DigitsModelBinder(context.Metadata.ModelType);
    }
}
