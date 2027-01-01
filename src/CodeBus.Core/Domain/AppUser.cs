namespace CodeBus.Core.Domain;

/// <summary>مستخدم النظام. كلمة المرور يضعها المالك، وتُحفظ مشفّرة (PBKDF2) لا كنص صريح.</summary>
public class AppUser
{
    public int Id { get; set; }
    public string UserName { get; set; } = string.Empty;

    /// <summary>بريد الدخول (اختياري) — يمكن الدخول به بدل اسم المستخدم.</summary>
    public string? Email { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public Role Role { get; set; } = Role.BookingClerk;
    public string? Phone { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>طلب المالك ٢٦ ديسمبر: الشاشات المعلَّمة بنجمة (مفضلة) محفوظة في حسابه لا في المتصفح.</summary>
    public string? FavoritesJson { get; set; }

    /// <summary>طلب المالك ٢٦ ديسمبر: درجة حجم خط الواجهة (٠ صغير · ١ عادي · ٢ كبير · ٣ كبير جدًا).</summary>
    public int? FontScale { get; set; }

    /// <summary>طلب المالك ٢٦ ديسمبر: أسماء الأقسام التي أغلقها المستخدم في القائمة (JSON) لتبقى كما تركها.</summary>
    public string? NavClosedJson { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastLoginAtUtc { get; set; }

    /// <summary>الحماية (١): عدد محاولات الدخول الفاشلة المتتالية. يُصفَّر بالدخول الناجح أو بقفل الحساب.</summary>
    public int FailedLoginCount { get; set; }

    /// <summary>الحماية (١): الحساب مقفل حتى هذا الوقت (UTC). فارغ = غير مقفل.</summary>
    public DateTime? LockedUntilUtc { get; set; }

    public bool IsLockedNow(DateTime utcNow) => LockedUntilUtc.HasValue && LockedUntilUtc.Value > utcNow;
    public int? CreatedByUserId { get; set; }
    public int? OfficeId { get; set; }
    public Office? Office { get; set; }

    public bool IsOwner => Role == Role.Owner;

    /// <summary>
    /// الحماية (٢٦ ديسمبر): الحساب مُلزم بتغيير كلمته قبل الاستخدام. تُضبط عند وضع المالك كلمة لحساب،
    /// فيُجبر الموظف على تغييرها لنفسه في أول دخول، فلا تبقى كلمة مشتركة تعرفها إدارة.
    /// </summary>
    public bool MustChangePassword { get; set; }

    /// <summary>
    /// نطاق المكاتب المسموحة (البند: الصلاحيات على البيانات) — أرقام مكاتب مفصولة بفاصلة.
    /// **فارغ = سلوك الدور كما هو اليوم** (المالك والمدير: كل المكاتب · الباقي: مكتبه).
    /// </summary>
    public string? OfficeScope { get; set; }

    /// <summary>
    /// تجاوزات فردية على مصفوفة الصلاحيات: "+ViewTreasury,-CancelTicket".
    /// فارغ = لا تجاوز. المالك لا تُسحب منه صلاحية أبدًا.
    /// </summary>
    public string? PermOverrides { get; set; }
}
