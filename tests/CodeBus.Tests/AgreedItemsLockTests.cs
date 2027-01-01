using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أقفال البنود المتفق عليها مع المالك: لا يمر البناء إن تغيّر أي بند بلا علم.
/// كل اختبار يقرأ الملف الأصلي ويؤكد وجود السلوك المتفق عليه.
/// </summary>
public class AgreedItemsLockTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "الشريط العلوي: «متصل» فقط، بلا تغيير كلمة المرور وبلا خروج")]
    public void Topbar_Has_Only_Online_Pill()
    {
        var layout = Read("Views", "Shared", "_Layout.cshtml");
        var start = layout.IndexOf("<header class=\"topbar\">", StringComparison.Ordinal);
        Assert.True(start > 0);
        var end = layout.IndexOf("</header>", start, StringComparison.Ordinal);
        var header = layout[start..end];
        Assert.Contains("متصل", header);
        Assert.DoesNotContain("ChangePassword", header);
        Assert.DoesNotContain("Logout", header);
    }

    [Fact(DisplayName = "خروج أسفل القائمة الجانبية، وتغيير كلمة المرور داخل الإعدادات")]
    public void Logout_In_Sidebar_And_Password_In_Settings()
    {
        var layout = Read("Views", "Shared", "_Layout.cshtml");
        Assert.Contains("sidebar-exit", layout);
        Assert.Contains("asp-action=\"Logout\"", layout);
        var settings = Read("Views", "Settings", "Index.cshtml");
        Assert.Contains("asp-action=\"ChangePassword\"", settings);
        Assert.Contains("١٠. كلمة مرور الدخول بالبريد", settings);
    }

    [Fact(DisplayName = "فلاتر الرحلات: اليوم والغد بتاريخ، والمفعّل يُبرز بعلامة ✓ وصنف qf-on")]
    public void Trips_Filters_Have_Href_And_Active_State()
    {
        var view = Read("Views", "Trips", "Index.cshtml");
        Assert.Contains("qf-on", view);
        Assert.Contains("اليوم", view);
        Assert.Contains("الغد", view);
        Assert.Contains("بتاريخ", view);
        Assert.Contains("Url.Action(\"Index\", \"Trips\", new { group = Model.Group, date = dayToday })", view);
        Assert.Contains("Url.Action(\"Index\", \"Trips\", new { group = Model.Group, date = dayTomorrow })", view);
        var css = Read("wwwroot", "css", "site.css");
        Assert.Contains(".qf-on", css);
    }

    [Fact(DisplayName = "حذف الرحلات الملغاة: داخل قائمة الملغاة، ببطاقة وتأكيد، وللمالك والمدير، وبتسجيل تدقيق")]
    public void Purge_Cancelled_Is_Guarded_And_Logged()
    {
        var view = Read("Views", "Trips", "Index.cshtml");
        Assert.Contains("purgeCard", view);
        Assert.Contains("Model.Status == TripStatus.Cancelled", view);
        Assert.Contains("User.IsInRole(\"Owner\") || User.IsInRole(\"Manager\")", view);
        Assert.Contains("confirm(", view);
        var svc = Read("..", "CodeBus.Core", "Services", "TripService.cs");
        Assert.Contains("PurgeCancelledAsync", svc);
        Assert.Contains("_audit.Log(actor, \"حذف رحلة ملغاة مع حركتها المالية\"", svc);
    }

    [Fact(DisplayName = "«بواسطة»: اسم البائع اللاتيني لمالك/مدير بلا مكتب، واسم المكتب للموظف")]
    public void ByLine_Uses_Seller_Name_In_Latin()
    {
        var ctrl = Read("Controllers", "TicketsController.cs");
        Assert.Contains("LatinOnly", ctrl);
        Assert.Contains("ByName = byName", ctrl);
        var view = Read("Views", "Tickets", "View.cshtml");
        Assert.Contains("بواسطة <b>@Model.ByName</b>", view);
    }

    [Fact(DisplayName = "عدّاد الأداء: بطاقة للمالك والمدير فقط وبأسماء عربية للصفحات")]
    public void Perf_Card_Is_Role_Gated_And_Arabic()
    {
        var home = Read("Views", "Home", "Index.cshtml");
        Assert.Contains("perfCard", home);
        Assert.Contains("PerfLabels.Name(row.Path)", home);
        Assert.Contains("قياس الخادم", home);
        var ctrl = Read("Controllers", "HomeController.cs");
        Assert.Contains("ViewData[\"Perf\"] = _perf.Summary();", ctrl);
        Assert.Contains("role is Role.Owner or Role.Manager", ctrl);
    }

    [Fact(DisplayName = "النسخ الاحتياطي: زر «إضافة السجلات الناقصة فقط» يضيف ولا يمسّ القائم")]
    public void Backup_Merge_Missing_Exists()
    {
        var view = Read("Views", "Backup", "Index.cshtml");
        Assert.Contains("MergeMissing", view);
        Assert.Contains("إضافة السجلات الناقصة فقط", view);
        var svc = Read("..", "CodeBus.Core", "Services", "BackupService.cs");
        Assert.Contains("MergeMissingAsync", svc);
        Assert.Contains("INSERT OR IGNORE INTO main.", svc);
        Assert.Contains("before-merge-", svc);
    }

    [Fact(DisplayName = "المستخدمون: زر «تعيين كلمة مرور» ظاهر بجانب كل مستخدم")]
    public void Users_Have_Set_Password_Button()
    {
        var view = Read("Views", "Users", "Index.cshtml");
        Assert.Contains("🔑 تعيين كلمة مرور", view);
        Assert.Contains("asp-action=\"SetPassword\"", view);
    }

    [Fact(DisplayName = "قيود اليومية: زر «ترحيل الناقص الآن» يمنع الازدواج")]
    public void Ledger_Has_Post_Missing_Button()
    {
        var view = Read("Views", "Accounting", "Ledger.cshtml");
        Assert.Contains("PostMissing", view);
        Assert.Contains("ترحيل الناقص الآن", view);
        var ctrl = Read("Controllers", "AccountingController.cs");
        Assert.Contains("public async Task<IActionResult> PostMissing", ctrl);
        var svc = Read("..", "CodeBus.Core", "Services", "TreasuryPostingService.cs");
        Assert.Contains("SourceType", svc);
        Assert.Contains("PostPendingAsync", svc);
    }

    [Fact(DisplayName = "ورديتي: طباعة كشف الوردية المفتوحة والمقفلة")]
    public void Shift_Has_Print_For_Open_Shift()
    {
        var view = Read("Views", "Treasury", "Shift.cshtml");
        Assert.Contains("طباعة كشف الوردية", view);
        Assert.Contains("طباعة كشف آخر وردية", view);
    }

    [Fact(DisplayName = "الإعدادات: قسم ١٠ موجود وبلا زر إرسال رابط الاستعادة")]
    public void Settings_Section10_Has_No_Reset_Button()
    {
        var view = Read("Views", "Settings", "Index.cshtml");
        Assert.Contains("١٠. كلمة مرور الدخول بالبريد", view);
        Assert.Contains("١١. معاينة التذكرة", view);
        Assert.DoesNotContain(">أرسل رابط تعيين كلمة المرور", view);
    }

    [Fact(DisplayName = "الرحلات الخارجية محجوبة عن غير المالك والمدير والمحاسب")]
    public void External_Trips_Are_Role_Limited()
    {
        // بعد فصلها في شاشة مستقلة (٢٧ ديسمبر) انتقل الحارس إلى متحكمها، والرحلات العادية تحوّل إليها.
        var ext = Read("Controllers", "ExternalTripsController.cs");
        Assert.Contains("Role.Owner or Role.Manager or Role.Accountant", ext);
        Assert.Contains("Denied", ext);
        var trips = Read("Controllers", "TripsController.cs");
        Assert.Contains("RedirectToAction(\"Index\", \"ExternalTrips\")", trips);
    }

    [Fact(DisplayName = "تغيير الصلاحيات: سجل التدقيق يحمل الدور القديم والجديد ومن نقله بين المكاتب")]
    public void User_Role_Change_Logs_Old_And_New()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Core", "Services", "AuthService.cs"));
        var src = File.ReadAllText(path);
        Assert.Contains("var oldRole = user.Role;", src);
        Assert.Contains("var roleChanged = oldRole != role;", src);
        Assert.Contains("oldRole.Ar() + \" ← \" + role.Ar()", src);
        Assert.Contains("النقل: ", src);
        Assert.Contains("\"تعديل مستخدم\"", src);
    }

    [Fact(DisplayName = "رسائل التحقق بالعربية: كل حقل ناقص يعطي نصًا عربيًا واضحًا لا رسالة المتصفح الإنجليزية")]
    public void Validation_Messages_Are_Arabic()
    {
        var js = Read("wwwroot", "js", "site.js");
        Assert.Contains("رسائل التحقق بالعربية", js);
        Assert.Contains("مطلوب — لا تتركه فارغًا", js);
        Assert.Contains("أدخل بريدًا إلكترونيًا صحيحًا", js);
        Assert.Contains("document.addEventListener('invalid'", js);
        Assert.Contains("setCustomValidity", js);
    }

    [Fact(DisplayName = "تقرير ربحية الرحلات الخارجية: الصفحة موجودة وفي مركز التقارير، وتحسب المقترح مقابل المعتمد")]
    public void Ext_Profit_Report_Exists_And_Is_Linked()
    {
        var ctrl = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Web", "Controllers", "ReportsController.cs")));
        Assert.Contains("public async Task<IActionResult> ExtProfit", ctrl);
        Assert.Contains("record ExtProfitRow", ctrl);
        var center = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Web", "Controllers", "ReportsCenterController.cs")));
        Assert.Contains("/Reports/ExtProfit", center);
        var view = Read("Views", "Reports", "ExtProfit.cshtml");
        Assert.Contains("حسب الجهة / الوكيل", view);
        Assert.Contains("تفصيل كل رحلة", view);
        Assert.Contains("ربح الكيلومتر", view);
    }

    [Fact(DisplayName = "حارس نوع عمود «ذهاب وعودة»: يُضاف nullable ويُحوَّل إلى bit — درس انقطاع ١:٢٠ ص")]
    public void ExtRoundTrip_Column_Is_Nullable_Then_Bit()
    {
        var src = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Core", "Data", "DatabaseInitializer.cs")));
        Assert.Contains("ADD [ExtRoundTrip] bit NULL;", src);
        Assert.Contains("ALTER COLUMN [ExtRoundTrip] bit NULL;", src);
        Assert.Contains("t.name IN ('nvarchar','varchar','nchar','char','text','ntext')", src);
        Assert.DoesNotContain("ADD [ExtRoundTrip] bit NOT NULL", src);
    }
}
