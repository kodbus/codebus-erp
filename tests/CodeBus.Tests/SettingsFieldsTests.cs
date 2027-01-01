using CodeBus.Core.Data;
using CodeBus.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>اختبارات قفل: حقول القسم الأول في الإعدادات تُحفظ وتُقرأ من قاعدة البيانات بعد إعادة التشغيل.</summary>
public class SettingsFieldsTests
{
    [Fact(DisplayName = "الإعدادات: مدة التثبيت ومقاس الورق وشكل التذكرة وسطر «بواسطة» تُحفظ وتُقرأ")]
    public async Task Section_One_Fields_Persist()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<SettingsService>();

        await svc.SetAsync(SettingsService.HoldMinutes, "25");
        await svc.SetAsync(SettingsService.PaperSize, "58");
        await svc.SetAsync(SettingsService.TicketDesign, "plain");
        await svc.SetAsync(SettingsService.PrintBy, "0");

        // قراءة جديدة من نفس القاعدة — كأن البرنامج أعيد تشغيله.
        using var scope2 = app.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var svc2 = new SettingsService(db2);
        var all = await svc2.AllAsync();

        Assert.Equal("25", all[SettingsService.HoldMinutes]);
        Assert.Equal("58", all[SettingsService.PaperSize]);
        Assert.Equal("plain", all[SettingsService.TicketDesign]);
        Assert.Equal("0", all[SettingsService.PrintBy]);
    }

    [Fact(DisplayName = "الإعدادات: إشعار الحجز الأولين يُحفظ ويُقرأ")]
    public async Task Notify_First_Two_Persists()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<SettingsService>();
        await svc.SetAsync(SettingsService.NotifyFirstTwo, "1");
        using var scope2 = app.Services.CreateScope();
        var svc2 = new SettingsService(scope2.ServiceProvider.GetRequiredService<CodeBusDbContext>());
        var all = await svc2.AllAsync();
        Assert.Equal("1", all[SettingsService.NotifyFirstTwo]);
    }

    [Fact(DisplayName = "شاشة الإعدادات: القسم الأول بالحقول التسعة وبنفس ترتيب القديمة")]
    public void Settings_View_Has_Section_One()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Settings", "Index.cshtml");
        var v = File.ReadAllText(Path.GetFullPath(path));
        var order = new[]
        {
            "١. بيانات الشركة والطباعة",
            "اسم الشركة (يظهر على التذكرة)",
            "هاتف الشركة (يظهر على التذكرة)",
            "نسبة الخصم عند إلغاء التذكرة (%)",
            "مدة تثبيت الحجز المؤقت (بالدقيقة)",
            "مقاس ورق طابعة التذاكر",
            "الإزاحة الأفقية للطباعة (ملم)",
            "شكل التذكرة المطبوعة",
            "اسم طابعة التذاكر في ويندوز",
            "طباعة سطر «بواسطة»",
            "٣. نسخة احتياطية من بياناتك",
            "٤. المكاتب",
            "٧. النسخة الاحتياطية اليومية",
            "٨. إشعارات الحجز الأولين",
            "٩. تعليق البيع",
            "١٠. كلمة مرور الدخول بالبريد",
            "١١. معاينة التذكرة وأزرار الصف"
        };
        var last = -1;
        foreach (var label in order)
        {
            var at = v.IndexOf(label, last + 1, StringComparison.Ordinal);
            Assert.True(at >= 0, "ناقص في الإعدادات: " + label);
            Assert.True(at > last, "خارج الترتيب: " + label);
            last = at;
        }
    }
}

/// <summary>اختبارات قفل: شاشة المستخدمين بشكل القديمة (الأدوار وصلاحياتها + الأعمدة + أزرار الصف).</summary>
public class UsersScreenTests
{
    [Fact(DisplayName = "المستخدمون: جدول الأدوار وصلاحياتها وأعمدة القديمة وأزرار الصف الحمراء")]
    public void Users_View_Matches_Old_Shape()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Users", "Index.cshtml");
        var v = File.ReadAllText(Path.GetFullPath(path));

        var order = new[]
        {
            "الأدوار وصلاحياتها",
            "<th>الدور</th>", "<th>يملك</th>", "<th>لا يملك</th>",
            "<b>وكيل بالعمولة:</b> يحجز مثل الموظف وتُحسب عمولته",
            "<th>الاسم</th>", "<th>الصلاحية</th>", "<th>النوع</th>", "<th>الحالة</th>",
            "النوع والعمولة", "ربط الموظف", "🔑 تعيين كلمة مرور", "إيقاف"
        };
        var last = -1;
        foreach (var label in order)
        {
            var at = v.IndexOf(label, last + 1, StringComparison.Ordinal);
            Assert.True(at >= 0, "ناقص في شاشة المستخدمين: " + label);
            Assert.True(at > last, "خارج الترتيب: " + label);
            last = at;
        }
        Assert.Contains("مدير · كامل دائمًا", v);
        Assert.Contains("مدير عام", v);
        Assert.DoesNotContain("الهاتف", v);
        // الاسم أولًا ثم البريد تحته مرة واحدة — لا تكرار
        Assert.Contains("var secondLine", v);
        Assert.Contains("officeName", v);
    }

    [Fact]
    public void شاشة_الكراسي_والتذاكر_بنصوص_القديمة_ومؤشراتها()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var v = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Views", "Tickets", "Search.cshtml"));
        var c = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Controllers", "TicketsController.cs"));
        foreach (var label in new[]
        {
            "كراسي وتذاكر الصعيد", "كراسي وتذاكر القاهرة",
            "بيع التذاكر وخريطة المقاعد وكشف الحجوزات — مجموعة",
            "🎫 حجز جديد",
            "تذاكر بيعت اليوم", "محصّل اليوم", "متبقٍ على الركاب", "تذاكر ملغاة",
            "سارية", "عليها متبقٍ", "ملغاة", "الكل",
            "🔍 اسم أو هاتف أو خط", "تاريخ الرحلة",
            "لا تذاكر مطابقة لهذه الفلاتر. امسح التاريخ أو اختر «الكل» لرؤية تذاكر الفترة كلها.",
            "<th>الراكب</th>", "<th>الهاتف</th>", "<th>الرحلة</th>", "<th>المقعد</th>",
            "<th>السعر</th>", "<th>المدفوع</th>", "<th>الحالة</th>",
            "مدفوعة", "متبقي"
        })
            Assert.Contains(label, v);
        // الفلاتر والتاريخ والمؤشرات تُحسب في الكونترولر لا في الصفحة
        Assert.Contains("IndicatorsAsync", c);
        Assert.Contains("\"due\"", c);
        Assert.Contains("\"cancelled\"", c);
    }

    [Fact]
    public void نافذة_بيع_تذكرة_منبثقة_بنصوص_القديمة()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var v = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Views", "Trips", "Details.cshtml"));
        Assert.Contains("id=\"ticketModal\"", v);
        Assert.Contains("بيع تذكرة", v);
        foreach (var label in new[]
        {
            "اسم الراكب", "رقم الهاتف", "محطة الصعود", "محطة النزول",
            // «ملاحظة» و«عدد الشنط (تكتات)» القديمة حُذفتا بأمر المالك 23 ديسمبر (رسالته 232229313).
            "عدد التذاكر · سعر التذكرة · الإجمالي",
            // «المدفوع الآن» صار أربع خانات مبالغ في نافذتي البيع والتأكيد (أمر المالك 23 ديسمبر).
            "المبالغ حسب طريقة الدفع", "المدفوع = نقدي + محفظة إلكترونية + إنستاباي",
            "عدد الشنط", "💺 اختيار المقاعد", "تأكيد الحجز"
        })
            Assert.Contains(label, v);
        Assert.Contains("modal.classList.add('show')", v);
        Assert.Contains("tmClose", v);

        // نافذة «تأكيد المقعد»: أزرار نقدي/محفظة/إنستاباي حُذفت وبقي الاشتراك وحده، والخانات الأربع باقية.
        var chStart = v.IndexOf("id=\"chModal\"", StringComparison.Ordinal);
        Assert.True(chStart > 0);
        var ch = v.Substring(chStart, Math.Min(4000, v.Length - chStart));
        Assert.DoesNotContain("chPick('cash')", ch);
        Assert.DoesNotContain("chPick('wallet')", ch);
        Assert.DoesNotContain("chPick('insta')", ch);
        Assert.Contains("chPick('sub')", ch);
        Assert.Contains("name=\"paidCash\"", ch);
        Assert.Contains("name=\"paidWallet\"", ch);
        Assert.Contains("name=\"paidInsta\"", ch);
        Assert.Contains("name=\"paidSub\"", ch);
    }

    [Fact]
    public void شاشة_ورديتي_بنصوص_القديمة()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var v = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Views", "Treasury", "Shift.cshtml"));
        foreach (var label in new[]
        {
            "ورديتي", "كشف إقفال الوردية وتسليم النقدية", "▶️ بدء الوردية", "🔄 تحديث الأرقام",
            "لا توجد وردية مفتوحة",
            "افتح وردية عند بداية العمل، ثم أقفلها في نهايته. لا يمكن فتح وردية جديدة قبل إقفال التي قبلها.",
            "آخر وردية", "التذاكر", "المسلَّم", "الفرق", "التوقيع",
            "🖨️ طباعة كشف آخر وردية", "لم تُقفل أي وردية بعد.",
            "سجل الورديات", "البداية", "الإقفال", "تذاكر", "المتوقع", "مطابق", "＋ سريع"
        })
            Assert.Contains(label, v);
    }

    [Fact]
    public void شاشة_الحضور_بنصوص_القديمة()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var v = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Views", "Attendance", "Index.cshtml"));
        var c = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Controllers", "AttendanceController.cs"));
        foreach (var label in new[]
        {
            "الحضور والانصراف",
            "تسجيل الحضور والانصراف وحساب التأخير والخصم لكل موظف على جدوله",
            "⚙️ إعدادات الخصم", "🖨️ طباعة الشهر", "لوحة اليوم", "الملخص الشهري",
            "حاضر", "متأخر", "غائب", "لم يسجل", "خصم اليوم",
            "<th>الجدول</th>", "<th>تأخير</th>", "<th>انصراف مبكر</th>", "<th>خصم</th>", "<th>الحالة</th>",
            "تصحيح", "حفظ التصحيح",
            "القاعدة المطبقة", "أيام العمل الافتراضية",
            "خصم الحضور = خصم التأخير والانصراف المبكر + قيمة أيام الغياب (المرتب ÷ 30). يُضاف تلقائيًا في نموذج صرف المرتب."
        })
            Assert.Contains(label, v);
        Assert.Contains("SaveConfig", c);
        Assert.Contains("UpdateTimesAsync", c);
    }

    [Fact]
    public void شاشة_بوليصات_الشحن_بنصوص_القديمة()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var v = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Views", "Shipments", "Index.cshtml"));
        var c = File.ReadAllText(Path.Combine(root, "src", "CodeBus.Web", "Controllers", "ShipmentsController.cs"));
        foreach (var label in new[]
        {
            "بوليصات الشحن", "قائمة كل بوليصات الشحن", "＋ بوليصة جديدة",
            "ابحث برقم البوليصة أو اسم الراسل أو المرسل إليه أو الموبايل",
            "لا توجد بوليصات بعد.", "بوليصة شحن جديدة"
        })
            Assert.Contains(label, v);
        Assert.Contains("string? q", c);
    }
}
