namespace CodeBus.Core.Domain;

/// <summary>أدوار النظام. المالك هو أعلى سلطة ولا يُحذف.</summary>
public enum Role
{
    Owner = 1,
    Manager = 2,
    Accountant = 3,
    Supervisor = 4,
    BookingClerk = 5,

    /// <summary>
    /// دور «استيراد بتروآب» (أمر main ٢٨ ديسمبر): حساب آلي للجالب الصباحي.
    /// لا يملك إلا استيراد ملف التعبئات — لا خزائن ولا دفتر ولا تذاكر ولا أسطول ولا صلاحيات.
    /// </summary>
    PetroAppImport = 6,

    /// <summary>
    /// دور «مدرب» (أمر المالك ١ يناير): جلسة تدريب مؤقتة برابط موقّع بلا اسم ولا كلمة سر.
    /// يبيع ويطبع ويتنقل فقط — بلا مستخدمين ولا إعدادات ولا خزينة ولا مرتبات ولا حذف ولا تقارير مالية.
    /// </summary>
    Trainer = 7
}

public enum TripStatus
{
    Scheduled = 1,
    Departed = 2,
    Completed = 3,
    Cancelled = 4
}

public enum TicketStatus
{
    Issued = 1,
    Cancelled = 2,
    /// <summary>راكب لم يستقلّ والحافلة انطلقت (طلب المالك ٢٤ ديسمبر) — تُطبَّق عليه سياسة عدم الحضور.</summary>
    NoShow = 3,
    /// <summary>حجز بلا اتصال تعارض مقعده عند المزامنة (مواصفة المالك ٢٦ ديسمبر) — يبقى للمراجعة ولا يُلغى ولا يُكتب فوقه.</summary>
    PendingReview = 4
}

public enum LedgerDirection
{
    In = 1,
    Out = 2
}

/// <summary>الصلاحيات الدقيقة التي تُمنح لكل دور.</summary>
public enum Capability
{
    ViewDashboard = 1,
    ViewTrips = 2,
    CreateTrip = 3,
    ChangeTripStatus = 4,
    ViewTickets = 5,
    BookTicket = 6,
    CancelTicket = 7,
    ViewTreasury = 8,
    AddTreasuryEntry = 9,
    ViewAudit = 10,
    ManageUsers = 11,
    ViewFleet = 12,
    ManageFleet = 13,
    ManageOffices = 14,

    /// <summary>
    /// «مسؤول الصيانة» (أمر المالك ٢٨ ديسمبر): صلاحية مستقلة تفتح شاشات الصيانة وحدها —
    /// بلاغات الأعطال، التذاكر، الوقائية، الإطارات، قطع الغيار وطلب الشراء، الضمان، تقرير الصيانة.
    /// لا تفتح تعديل بيانات الحافلات والسائقين، ولا الخزينة، ولا التذاكر المالية.
    /// تُمنح استثناءً فرديًا من شاشة الصلاحيات بيد المالك، فوق صلاحيات الدور بلا حذف شيء منها.
    /// </summary>
    ManageMaintenance = 15,

    /// <summary>استيراد ملف تعبئات بتروآب فقط — لدور الاستيراد الآلي وللمالك والمدير.</summary>
    ImportPetroApp = 16,

    /// <summary>
    /// شاشة «الكاميرات» والبث المباشر (قرار المالك ٣١ ديسمبر): للمالك والمديرين فقط.
    /// لا تفتحها شاشة ولا رابط لمحاسب أو مشرف أو موظف حجز، والحجب في الخادم لا في الشاشة.
    /// </summary>
    ViewCameras = 17,

    /// <summary>
    /// «شاشات الإدارة للقراءة» (أمر المالك ١ يناير): تفتح شاشات الإدارة الحسّاسة للمدرب بلا منحه إدارة المستخدمين —
    /// النسخ الاحتياطي · المكافآت · نهاية الخدمة · الفرق · البصمة · أرشيف/فحص/استيراد/إعدادات البيع.
    /// الكتابة في هذه الشاشات تبقى بصلاحية إدارة المستخدمين (المالك وحده).
    /// </summary>
    ViewAdmin = 18
}

public static class ArabicNames
{
    public static string Ar(this Role role) => role switch
    {
        Role.Owner => "المالك",
        Role.Manager => "مدير",
        Role.Accountant => "محاسب",
        Role.Supervisor => "مشرف",
        Role.BookingClerk => "موظف حجز",
        Role.PetroAppImport => "استيراد بتروآب",
        Role.Trainer => "مدرب",
        _ => "غير معروف"
    };

    public static string Ar(this TripStatus status) => status switch
    {
        TripStatus.Scheduled => "مجدولة",
        TripStatus.Departed => "انطلقت",
        TripStatus.Completed => "مكتملة",
        TripStatus.Cancelled => "ملغاة",
        _ => "غير معروف"
    };

    public static string Ar(this TicketStatus status) => status switch
    {
        TicketStatus.Issued => "صادرة",
        TicketStatus.Cancelled => "ملغاة",
        TicketStatus.NoShow => "لم يحضر",
        _ => "غير معروف"
    };

    public static string Ar(this LedgerDirection direction) => direction switch
    {
        LedgerDirection.In => "داخل",
        LedgerDirection.Out => "خارج",
        _ => "غير معروف"
    };
}

/// <summary>مصفوفة الصلاحيات: كل دور يرى ويعمل ما يخصه فقط.</summary>
public static class Permissions
{
    private static readonly IReadOnlyDictionary<Role, Capability[]> Matrix =
        new Dictionary<Role, Capability[]>
        {
            [Role.Owner] = Enum.GetValues<Capability>(),

            [Role.Manager] = new[]
            {
                Capability.ViewDashboard, Capability.ViewTrips, Capability.CreateTrip,
                Capability.ChangeTripStatus, Capability.ViewTickets, Capability.BookTicket,
                Capability.CancelTicket, Capability.ViewTreasury, Capability.ViewAudit,
                Capability.ViewFleet, Capability.ManageFleet, Capability.ManageMaintenance,
                Capability.ImportPetroApp, Capability.ViewCameras
            },

            [Role.Accountant] = new[]
            {
                Capability.ViewDashboard, Capability.ViewTrips, Capability.ViewTickets,
                Capability.ViewTreasury, Capability.AddTreasuryEntry
            },

            // المشرف: ما أُعلن له فقط — لوحة، رحلات، تذاكر، وإلغاء تذكرة.
            // أُزيل عنه عرض سجل التدقيق وعرض الأسطول (أمر المالك ٢٦ ديسمبر) لأنهما أوسع من صلاحيته المعلنة.
            [Role.Supervisor] = new[]
            {
                Capability.ViewDashboard, Capability.ViewTrips, Capability.ViewTickets,
                Capability.CancelTicket
            },

            [Role.BookingClerk] = new[]
            {
                Capability.ViewDashboard, Capability.ViewTrips, Capability.ViewTickets,
                Capability.BookTicket, Capability.CancelTicket
            },

            // الحساب الآلي للجالب: الاستيراد وحده.
            [Role.PetroAppImport] = new[] { Capability.ImportPetroApp },

            // المدرب (تصحيح المالك ١:٠٠ م): كل شاشات البرنامج ووظائفه كالمدير —
            // الاستثناء الوحيد: شاشة المستخدمين والصلاحيات (ManageUsers) لأنها تكشف اسم المالك وصفته.
            [Role.Trainer] = AllExceptUsers()
        };

    /// <summary>كل الصلاحيات عدا إدارة المستخدمين والصلاحيات — لدور التدريب.</summary>
    private static Capability[] AllExceptUsers()
        => Enum.GetValues<Capability>().Where(c => c != Capability.ManageUsers).ToArray();

    public static bool Has(Role role, Capability capability)
        => Matrix.TryGetValue(role, out var list) && Array.IndexOf(list, capability) >= 0;

    public static IReadOnlyList<Capability> For(Role role)
        => Matrix.TryGetValue(role, out var list) ? list : Array.Empty<Capability>();
}
