namespace CodeBus.Web.Infrastructure;

/// <summary>تبويب داخل شاشة القسم: رابط لصفحة قائمة كما هي (بلا إعادة بناء أي شاشة).</summary>
public sealed record SectionTab(string Label, string Controller, string Action);

/// <summary>قسم من القائمة: عنوانه وتبويباته بالترتيب.</summary>
public sealed record SectionNav(string Key, string Title, IReadOnlyList<SectionTab> Tabs);

/// <summary>
/// أمر المالك ٢٧ ديسمبر («من داخل الشاشة»): كل قسم من القائمة يصبح مدخلًا واحدًا،
/// وداخل شاشته شريط تبويبات يفتح صفحات القسم نفسها. الطريقة (أ) التي وافق عليها main:
/// التبويبات **روابط** للصفحات القائمة، فلا تتغيّر أي شاشة ولا صلاحياتها ولا مساراتها.
/// </summary>
public static class SectionTabs
{
    public static readonly IReadOnlyList<SectionNav> Sections = new[]
    {
        new SectionNav("maintenance", "الصيانة", new[]
        {
            new SectionTab("تقرير الصيانة", "Fleet", "MaintenanceReport"),
            new SectionTab("قطع الغيار والمخزون", "Parts", "Index"),
            new SectionTab("فحص ما قبل الإقلاع", "PreTrip", "Index")
        }),
        new SectionNav("fleet", "الأسطول", new[]
        {
            new SectionTab("الأسطول والوقود", "Fleet", "Index"),
            new SectionTab("مستندات الأسطول", "Fleet", "Documents"),
            new SectionTab("ربط التتبع GPS", "Fleet", "Tracking"),
            new SectionTab("السائقون", "Drivers", "Index"),
            new SectionTab("المشرفون", "Supervisors", "Index"),
            new SectionTab("بتروآب", "Petroapp", "Index")
        }),
        new SectionNav("external", "الرحلات الخارجية", new[]
        {
            new SectionTab("الرحلات الخارجية", "ExternalTrips", "Index"),
            new SectionTab("تقرير الربحية", "Reports", "ExtProfit")
        }),
        new SectionNav("daily", "التشغيل اليومي", new[]
        {
            new SectionTab("حركة اليوم", "Operations", "Index"),
            new SectionTab("الرحلات", "Trips", "Index"),
            new SectionTab("الكراسي والتذاكر", "Tickets", "Search"),
            new SectionTab("المقاعد المتاحة", "Trips", "Seats"),
            new SectionTab("جدول الرحلات", "Schedules", "Index"),
            new SectionTab("فاحص الجدول", "Trips", "ScheduleCheck"),
            // أمر المالك ٣١ ديسمبر: أُخفيت شاشة «الكاشير بالباركود». الرجوع = إرجاع هذا السطر
            // و`ScreenSwitches.BarcodeCashier = true` (الكود كله باقٍ، لا محو).
            // new SectionTab("الكاشير بالباركود", "Scan", "Index"),
            new SectionTab("سجل المفقودات", "LostItems", "Index"),
            new SectionTab("بوليصات الشحن", "Shipments", "Index"),
            new SectionTab("تتبّع الحافلة", "Tracking", "Index")
        }),
        new SectionNav("sales", "البيع والتذاكر", new[]
        {
            new SectionTab("الحجوزات المؤقتة", "Holds", "Index"),
            new SectionTab("إلغاء الحجوزات", "Cancellations", "Index"),
            new SectionTab("الموافقات", "Approvals", "Index"),
            new SectionTab("موافقات الخصم", "Discounts", "Index"),
            new SectionTab("كوبونات الخصم", "Coupons", "Index"),
            new SectionTab("وكلاء الحجز", "Agents", "Index"),
            new SectionTab("طلب مقعد من مكتب", "SeatRequests", "Index"),
            new SectionTab("نقاط الركاب", "Loyalty", "Index"),
            new SectionTab("محفظة الراكب", "Wallet", "Index"),
            new SectionTab("الاشتراكات", "Subscriptions", "Index"),
            new SectionTab("متابعة العملاء", "FollowUps", "Index"),
            new SectionTab("عروض الأسعار", "Quotes", "Index"),
            new SectionTab("الفواتير الضريبية", "Invoices", "Index"),
            new SectionTab("المواسم", "Seasons", "Index")
        }),
        new SectionNav("routes", "الخطوط والمحطات", new[]
        {
            new SectionTab("الخطوط والمحطات", "Routes", "Index"),
            new SectionTab("أسعار المحطات", "Routes", "Fares"),
            new SectionTab("قوالب الخط", "LineTemplates", "Index")
        }),
        new SectionNav("offices", "المكاتب والتواصل", new[]
        {
            new SectionTab("محادثة المكاتب", "OfficeChat", "Index"),
            new SectionTab("إعلانات الإدارة", "Announcements", "Index"),
            new SectionTab("تنبيه وصول الحافلة", "TripNotices", "Index"),
            new SectionTab("مقارنة المكاتب", "OfficeBoard", "Index"),
            new SectionTab("طلب دعم", "Support", "Index"),
            new SectionTab("رسالة جماعية", "Messages", "Index"),
            new SectionTab("المكاتب والفروع", "Offices", "Index")
        }),
        new SectionNav("money", "المال والخزينة", new[]
        {
            new SectionTab("الخزينة والتحصيل", "Treasury", "Index"),
            new SectionTab("خزينة الموظفين", "Treasury", "Holdings"),
            new SectionTab("ورديتي", "Treasury", "Shift"),
            new SectionTab("تحويل بين الخزائن", "Treasury", "TransferPage"),
            new SectionTab("سندات القبض والصرف", "Treasury", "Vouchers"),
            new SectionTab("الخزائن", "CashBoxes", "Index"),
            new SectionTab("التحصيل", "Collections", "Index"),
            new SectionTab("المصروفات", "Expenses", "Index"),
            new SectionTab("السجل المالي", "FinLog", "Index"),
            new SectionTab("المحاسبة", "Accounting", "Index"),
            new SectionTab("قيود اليومية", "Accounting", "Ledger"),
            new SectionTab("ميزان المراجعة", "Accounting", "Trial"),
            new SectionTab("دليل الحسابات", "Accounting", "Accounts"),
            new SectionTab("خريطة الحسابات", "Accounting", "AccountMap"),
            new SectionTab("الأصول والإهلاك", "Accounting", "Assets"),
            new SectionTab("الموازنات التقديرية", "Accounting", "Budgets"),
            new SectionTab("خطابات الضمان", "Accounting", "Guarantees"),
            new SectionTab("تقرير المطابقة", "Accounting", "Recon"),
            new SectionTab("القوائم المالية", "Accounting", "Statements"),
            new SectionTab("السنوات المالية", "Accounting", "FiscalYears"),
            new SectionTab("إعداد المحاسبة", "Accounting", "Settings"),
            new SectionTab("العملاء والمستحقات", "Customers", "Index"),
            new SectionTab("الموردون", "Suppliers", "Index"),
            new SectionTab("عقود الشركات", "Contracts", "Index"),
            new SectionTab("فواتير المشتريات", "PurchaseInvoices", "Index"),
            new SectionTab("أوامر الشراء", "PurchaseOrders", "Index")
        }),
        new SectionNav("hr", "الموظفون والرواتب", new[]
        {
            new SectionTab("الموظفون", "Employees", "Index"),
            new SectionTab("مستندات الموظفين", "EmployeeDocs", "Index"),
            new SectionTab("الحضور والانصراف", "Attendance", "Index"),
            new SectionTab("الإجازات والطلبات", "Leaves", "Index"),
            new SectionTab("جدول الورديات", "Shifts", "Index"),
            new SectionTab("المرتبات", "Payroll", "Index"),
            new SectionTab("كشف التأمينات", "Payroll", "Insurance"),
            new SectionTab("المكافآت", "Bonuses", "Index"),
            new SectionTab("نهاية الخدمة", "EndOfService", "Index"),
            new SectionTab("الفرق", "Teams", "Index"),
            new SectionTab("أجهزة البصمة", "Fingerprint", "Index"),
            new SectionTab("بوابتي", "Me", "Index")
        }),
        new SectionNav("reports", "التقارير", new[]
        {
            new SectionTab("مركز التقارير", "ReportsCenter", "Index"),
            new SectionTab("التقارير", "Reports", "Overview"),
            new SectionTab("تقرير الموظفين", "Reports", "Staff"),
            new SectionTab("تقرير المكاتب", "Reports", "Offices"),
            new SectionTab("تقرير الحافلات", "Reports", "Buses"),
            new SectionTab("التقرير الشهري", "MonthlyReport", "Index"),
            new SectionTab("تقارير الموارد البشرية", "HrReports", "Index")
        }),
        new SectionNav("admin", "الإدارة والإعدادات", new[]
        {
            new SectionTab("المستخدمون والصلاحيات", "Users", "Index"),
            new SectionTab("الصلاحيات", "Permissions", "Index"),
            new SectionTab("سجل الموافقات", "ApprovalsLog", "Index"),
            new SectionTab("مركز الإشعارات", "Notifications", "Index"),
            new SectionTab("سجل التدقيق", "Audit", "Index"),
            new SectionTab("لوحة المالك", "Home", "Owner"),
            new SectionTab("خريطة الوحدات", "Home", "Modules"),
            new SectionTab("الإعدادات", "Settings", "Index"),
            new SectionTab("مركز الإعدادات", "Setup", "Center"),
            new SectionTab("البنوك", "Setup", "Banks"),
            new SectionTab("الشيكات", "Setup", "Cheques"),
            new SectionTab("طرق الدفع", "Setup", "PaymentMethods"),
            new SectionTab("فئات العملاء", "Setup", "CustomerCategories"),
            new SectionTab("قوائم الأسعار", "Setup", "PriceLists"),
            new SectionTab("قوائم الأصناف", "Setup", "ItemRefs"),
            new SectionTab("قوالب الرسائل", "Settings", "MessageTemplates"),
            new SectionTab("إعدادات البيع", "Settings", "SalesSettings"),
            new SectionTab("النسخ الاحتياطي", "Backup", "Index"),
            new SectionTab("دليل البرنامج", "Guide", "Index"),
            new SectionTab("تقويم العطلات", "Holidays", "Index")
        })
    };

    /// <summary>
    /// قرار المالك ٣١ ديسمبر: في شاشة «التشغيل اليومي» وحدها يُستبدل تبويب «الكاشير بالباركود»
    /// بتبويب «الحجوزات الإلكترونية» بنفس الشكل. صفحة الكاشير نفسها تبقى قائمة ومساراتها تعمل،
    /// وبقية شاشات القسم لا تتغيّر.
    /// </summary>
    private static readonly Dictionary<string, SectionTab> ScreenSwaps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Operations/Index"] = new SectionTab("الحجوزات الإلكترونية", "OnlineBookings", "Index")
    };

    /// <summary>التبويب المستبدَل في هذه الشاشة (المتحكم الذي يُخفى هنا) — «Scan».</summary>
    private const string ScreenSwapTarget = "Scan";

    /// <summary>خريطة «المتحكم/الإجراء» ← القسم. تُبنى مرة واحدة من التعريف أعلاه.</summary>
    private static readonly Dictionary<string, SectionNav> Index = Build();

    private static Dictionary<string, SectionNav> Build()
    {
        var map = new Dictionary<string, SectionNav>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Sections)
            foreach (var t in s.Tabs)
                map[t.Controller + "/" + t.Action] = s;
        return map;
    }

    /// <summary>القسم الذي تنتمي إليه هذه الشاشة، أو null إن لم تكن ضمن قسم بتبويبات.</summary>
    /// <summary>تبويبات هذه الشاشة بعد تطبيق الاستبدال الخاص بها (إن وُجد).</summary>
    public static IReadOnlyList<SectionTab> TabsFor(string? controller, string? action)
    {
        var section = For(controller, action);
        if (section is null) return Array.Empty<SectionTab>();
        var key = controller + "/" + (action ?? "Index");
        if (!ScreenSwaps.TryGetValue(key, out var replacement)) return section.Tabs;
        return section.Tabs
            .Select(t => string.Equals(t.Controller, ScreenSwapTarget, StringComparison.OrdinalIgnoreCase) ? replacement : t)
            .ToList();
    }

    public static SectionNav? For(string? controller, string? action)
    {
        if (string.IsNullOrWhiteSpace(controller)) return null;
        var key = controller + "/" + (action ?? "Index");
        return Index.TryGetValue(key, out var s) ? s : null;
    }
}
