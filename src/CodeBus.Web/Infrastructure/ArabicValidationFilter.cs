using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// يمنع أي رسالة تحقق إنجليزية من الظهور للمستخدم (أمر main ٢٧ ديسمبر).
/// رسائل ASP.NET الافتراضية («The LineName field is required.») تظهر بجانب رسائلنا العربية
/// فتخرج الشاشة بلغتين. هذا الفلتر يستبدل الإنجليزية بعربية واضحة، ويترك العربية كما هي.
/// </summary>
public sealed class ArabicValidationFilter : IActionFilter
{
    /// <summary>ترجمة الرسائل الإنجليزية المعروفة إلى عربية. المفتاح: نمط في النص الإنجليزي.</summary>
    public static readonly (string Needle, string Arabic)[] Map =
    {
        ("field is required", "هذا الحقل مطلوب."),
        ("is required", "هذا الحقل مطلوب."),
        ("maximum length", "النص أطول من المسموح."),
        ("must be a string", "نص غير صالح."),
        ("is not a valid", "القيمة غير صحيحة."),
        ("is not valid", "القيمة غير صحيحة."),
        ("is invalid", "القيمة غير صحيحة."),
        ("must be a number", "يجب أن يكون رقمًا."),
        ("must be between", "القيمة خارج المدى المسموح."),
        ("is not a valid email", "بريد إلكتروني غير صحيح."),
        ("could not be converted", "القيمة غير صحيحة.")
    };

    /// <summary>يعيد رسالة عربية إن كانت الرسالة إنجليزية معروفة، وإلا يعيد nil.</summary>
    public static string? Translate(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        var m = message.Trim();
        // رسالة عربية أصلًا: لا تُمسّ.
        if (m.Any(ch => ch >= '\u0600' && ch <= '\u06FF')) return null;
        foreach (var (needle, arabic) in Map)
            if (m.Contains(needle, StringComparison.OrdinalIgnoreCase)) return arabic;
        // أي رسالة لاتينية غير معروفة تُستبدل برسالة عامة عربية (لا نترك إنجليزية تظهر).
        if (m.Any(ch => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')))
            return "تحقق من هذه البيانات.";
        return null;
    }

    public void OnActionExecuting(ActionExecutingContext context)
    {
        var state = context.ModelState;
        if (state is null || state.IsValid) return;
        foreach (var key in state.Keys.ToList())
        {
            var entry = state[key];
            if (entry is null || entry.Errors.Count == 0) continue;
            for (var i = 0; i < entry.Errors.Count; i++)
            {
                var err = entry.Errors[i];
                var arabic = Translate(err.ErrorMessage);
                if (arabic is not null)
                {
                    entry.Errors.RemoveAt(i);
                    entry.Errors.Insert(i, new ModelError(arabic));
                    continue;
                }
                // رسالة من استثناء (بلا نص عربي): لا نعرض نص الاستثناء الإنجليزي للمستخدم.
                if (string.IsNullOrWhiteSpace(err.ErrorMessage) && err.Exception is not null)
                {
                    entry.Errors.RemoveAt(i);
                    entry.Errors.Insert(i, new ModelError("القيمة غير صحيحة."));
                }
            }
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
