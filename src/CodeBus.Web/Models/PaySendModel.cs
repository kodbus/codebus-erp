namespace CodeBus.Web.Models;

/// <summary>
/// أمر المالك ١ يناير ٢٠٢٧: بعد خانات الدفع المتفق عليها — اسم العميل، رقم محفظته أو إنستاباي،
/// زر واتساب يرسل رابط الدفع إلى ذلك الرقم، ثم «بيان» بتفاصيل العملية.
/// لا يُخزَّن شيء ولا يُولَّد رقم من عندنا: الخانات يملؤها الموظف أو العميل.
/// </summary>
public sealed record PaySendModel(
    string PayUrl,
    string Kind,
    IReadOnlyList<string> Lines,
    string? Name = null,
    string? Phone = null,
    int? OfficeId = null);
