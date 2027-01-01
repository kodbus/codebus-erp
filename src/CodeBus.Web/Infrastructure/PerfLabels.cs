namespace CodeBus.Web.Infrastructure;

/// <summary>أسماء عربية لمسارات الصفحات في عدّاد الأداء. أي مسار غير معروف يبقى كما هو بلا اختراع اسم.</summary>
public static class PerfLabels
{
    private static readonly Dictionary<string, string> Exact = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/"] = "الرئيسية",
        ["/Home"] = "الرئيسية",
        ["/Home/Index"] = "الرئيسية",
        ["/Home/Owner"] = "لوحة المالك",
        ["/Home/Modules"] = "خريطة الوحدات",
        ["/Account/Login"] = "الدخول",
        ["/Account/Logout"] = "خروج",
        ["/Account/Denied"] = "ممنوع",
        ["/Account/ChangePassword"] = "تغيير كلمة المرور",
        ["/Trips"] = "الرحلات",
        ["/Trips/Create"] = "رحلة جديدة",
        ["/Trips/Edit"] = "تعديل رحلة",
        ["/Trips/Details"] = "تفاصيل رحلة",
        ["/Trips/Seats"] = "المقاعد المتاحة",
        ["/Tickets"] = "الكراسي والتذاكر",
        ["/Tickets/Search"] = "الكراسي والتذاكر",
        ["/Tickets/View"] = "عرض تذكرة",
        ["/Tickets/Pdf"] = "تذكرة PDF",
        ["/Tickets/Print"] = "طباعة تذكرة",
        ["/Customers"] = "العملاء والمستحقات",
        ["/Users"] = "المستخدمون",
        ["/Users/Create"] = "مستخدم جديد",
        ["/Users/Edit"] = "تعديل مستخدم",
        ["/Fleet"] = "الأسطول والصيانة",
        ["/Fleet/Documents"] = "مستندات الأسطول",
        ["/Settings"] = "الإعدادات",
        ["/Backup"] = "النسخ الاحتياطي",
        ["/Accounting"] = "المحاسبة",
        ["/Accounting/Ledger"] = "قيود اليومية",
        ["/Accounting/Trial"] = "ميزان المراجعة",
        ["/Accounting/Recon"] = "تقرير المطابقة",
        ["/Accounting/Accounts"] = "دليل الحسابات",
        ["/Accounting/Settings"] = "إعداد المحاسبة",
        ["/Treasury"] = "الخزينة والتحصيل",
        ["/Treasury/Shift"] = "ورديتي",
        ["/Treasury/TransferPage"] = "تحويل بين الخزائن",
        ["/Expenses"] = "المصروفات",
        ["/Reports"] = "التقارير",
        ["/Reports/Overview"] = "التقارير",
        ["/Reports/Staff"] = "تقرير الموظفين",
        ["/Payroll"] = "المرتبات",
        ["/Suppliers"] = "الموردون",
        ["/PurchaseInvoices"] = "فواتير المشتريات",
        ["/Schedules"] = "جدول الرحلات",
        ["/Routes"] = "الخطوط والمحطات",
        ["/Routes/Fares"] = "أسعار المحطات",
        ["/Subscriptions"] = "الاشتراكات",
        ["/Messages"] = "رسالة جماعية",
        ["/Tracking"] = "تتبّع الحافلة",
        ["/Shipments"] = "بوليصات الشحن",
        ["/Parts"] = "المخزون وقطع الغيار",
        ["/Drivers"] = "السائقون",
        ["/Supervisors"] = "المشرفون",
        ["/Attendance"] = "الحضور والانصراف",
        ["/Employees"] = "الموظفون",
        ["/Audit"] = "سجل التدقيق",
        ["/Offices"] = "المكاتب والفروع",
        ["/Notifications"] = "مركز الإشعارات",
        ["/Collections"] = "التحصيل",
        ["/FinLog"] = "السجل المالي",
        ["/MonthlyReport"] = "التقرير الشهري",
        ["/Health"] = "فحص الحالة"
    };

    /// <summary>اسم عربي واضح للمسار، أو المسار نفسه إن لم يكن معروفًا.</summary>
    public static string Name(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        var p = path.Trim();
        if (Exact.TryGetValue(p, out var exact)) return exact;
        // مسار غير معروف: يُترك كما هو (بلا اختراع اسم).
        return p;
    }
}
