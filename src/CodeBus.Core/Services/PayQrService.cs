using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// رمز QR لدفع المكتب (أمر المالك ١ يناير): يُبنى من بيانات **مكتب العملية وحده** —
/// صورة QR المرفوعة للمكتب إن وُجدت، وإلا من رابط التحويل المباشر، وإلا رابط إنستاباي، وإلا رقم المحفظة.
/// لا يُستخدم أي بيانات مكتب آخر أبدًا.
/// </summary>
public static class PayQrService
{
    /// <summary>النص/الرابط الذي يُرمَّز. null = لا شيء يُعرض لهذا المكتب.</summary>
    public static string? TargetFor(Office? office)
    {
        if (office is null) return null;
        if (!string.IsNullOrWhiteSpace(office.PayLinkUrl)) return office.PayLinkUrl!.Trim();
        if (!string.IsNullOrWhiteSpace(office.InstaPayLink)) return office.InstaPayLink!.Trim();
        if (!string.IsNullOrWhiteSpace(office.WalletNumber)) return office.WalletNumber!.Trim();
        if (!string.IsNullOrWhiteSpace(office.InstaPayAddress)) return office.InstaPayAddress!.Trim();
        return null;
    }

    /// <summary>صورة QR المرفوعة للمكتب (إن وُجدت) — تُعرض كما هي.</summary>
    public static string? UploadedImageFor(Office? office)
        => string.IsNullOrWhiteSpace(office?.VodafoneQrUrl) ? null : office!.VodafoneQrUrl!.Trim();
}
