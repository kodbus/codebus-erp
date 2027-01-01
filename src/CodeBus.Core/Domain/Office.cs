namespace CodeBus.Core.Domain;

/// <summary>مكتب أو فرع. كل مكتب له رحلاته وتذاكره وخزينته، ولا يرى بيانات مكتب آخر.</summary>
public class Office
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>مجموعة المكتب: said (الصعيد) أو cairo (القاهرة). تُستخدم للفصل في القوائم والتقارير.</summary>
    public string? Group { get; set; }
    /// <summary>إحداثيات المكتب ورابط خريطته — تُعرض للراكب في صفحة التقييم (أمر المالك ٢٥ ديسمبر).</summary>
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public string? MapUrl { get; set; }

    // طلب المالك ٢٦ ديسمبر: بيانات الدفع الإلكتروني لكل مكتب على حدة + رمز عام عشوائي لرابط الدفع.
    public string? WalletNumber { get; set; }
    public string? InstaPayAddress { get; set; }
    /// <summary>رابط دفع إنستاباي الرسمي للشركة (يبدأ بـ https://ipn.eg/) — يفتح التطبيق على المستفيد جاهزًا (أمر المالك ١ يناير).</summary>
    public string? InstaPayLink { get; set; }

    /// <summary>رابط صورة QR فودافون كاش للتاجر (أمر المالك ٢:٣٢ ص) — يمسحه العميل من جهاز آخر.</summary>
    public string? VodafoneQrUrl { get; set; }

    /// <summary>هل رُفعت صورة باركود دفع (QR) لهذا المكتب (أمر المالك ٤:١٠ ص).</summary>
    public bool? HasPayQr { get; set; }

    /// <summary>رابط دفع خاص بالمكتب (vf.eg أو إنستاباي) — يُعرض في صفحة الدفع بدل رابط الشركة إن وُجد.</summary>
    public string? PayLinkUrl { get; set; }
    public string? PayToken { get; set; }

    /// <summary>عنوان كاميرات المكتب (UniEase أو صفحة جهاز التسجيل). فارغ = لا كاميرات مسجَّلة (أمر المالك ٣٠ ديسمبر).</summary>
    public string? CamerasUrl { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
