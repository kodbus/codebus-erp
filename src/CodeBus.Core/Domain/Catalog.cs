namespace CodeBus.Core.Domain;

/// <summary>سجل البنوك: أسماء البنوك والحسابات المستخدمة (طلب المالك ٢٤ ديسمبر — من شاشات عصب).</summary>
public class BankAccount
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? AccountNumber { get; set; }
    /// <summary>كود الحساب في دليل الحسابات (اختياري) — مثل 1020 بنك.</summary>
    public string? AccountCode { get; set; }
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>طرق الدفع: تُعرض في الشاشات، ولكل طريقة أصل ثابت يحدد حساب القيد (نقدي/محفظة/إنستاباي/بطاقة/اشتراك).</summary>
public class PaymentMethodSetting
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>cash · wallet · insta · card · sub — أصل الترحيل المحاسبي.</summary>
    public string BaseKind { get; set; } = "cash";
    public int Sort { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>فئات العملاء (جملة، تجزئة…).</summary>
public class CustomerCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>نسبة خصم افتراضية للفئة (لا تُطبَّق على البيع بعد — تحتاج قرار المالك).</summary>
    public decimal DiscountPercent { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>قائمة أسعار: تُسند لفئة عملاء أو لعميل بعينها، بنسبة خصم.</summary>
public class PriceList
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? CustomerCategoryId { get; set; }
    public int? CustomerId { get; set; }
    public decimal DiscountPercent { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
