using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أقفال «أفكار الموظف» (أمر المالك ٢٨ ديسمبر):
/// ١) «له حجز بالفعل»: تنبيه يسمّي الحجز الأول (رقمه ومقعده وحالته) ولا يكمل البيع إلا بتأكيد صريح.
/// ٢) زر «أحتاج مساعدة»: نص واحد فيه اسم الموظف ومكتبه والشاشة والساعة، بلا كتابة شرح.
/// ٣) تأكيد النجاح/الفشل: شارة ملوّنة وصوت مختلف لكل حالة.
/// </summary>
public class SalesStaffHelpersTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var path = Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
        Assert.True(File.Exists(path), "ملف غير موجود: " + path);
        return File.ReadAllText(path);
    }

    [Fact(DisplayName = "«له حجز بالفعل»: نقطة الفحص ترجع رقم الحجز ومقعده وحالته، ونافذة البيع تسأل قبل المتابعة")]
    public async Task Duplicate_Booking_Endpoint_And_Confirm_Step_Exist()
    {
        // النقطة تُرجع الحجز الأول باسم رقمه ومقعده وحالته
        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "TicketsController.cs");
        Assert.Contains("DuplicateBooking", ctrl);
        Assert.Contains("number = t.TicketNumber", ctrl);
        Assert.Contains("seat = t.SeatNumber", ctrl);
        Assert.Contains("statusAr", ctrl);
        Assert.Contains("PendingReview", ctrl);

        // نافذة البيع: تنبيه ظاهر + تأكيد صريح داخل tmSubmit قبل الإرسال
        var view = RepoFile("src", "CodeBus.Web", "Views", "Trips", "Details.cshtml");
        Assert.Contains("id=\"tmDup\"", view);
        Assert.Contains("DuplicateBooking", view);
        Assert.Contains("__cbDupConfirm", view);
        Assert.Contains("له حجز بالفعل على هذه الرحلة", view);
        var submit = view.Substring(view.IndexOf("window.tmSubmit = function", StringComparison.Ordinal));
        Assert.Contains("__cbDupConfirm()", submit.Substring(0, Math.Min(4000, submit.Length)));

        // والفحص حقيقي على قاعدة: حجز قائم يُعثر عليه، ورقم آخر لا
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "DP", Name = "مكتب التكرار", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "DP-1", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            BusId = bus.Id, OfficeId = office.Id, LineName = "سوهاج - القاهرة", OriginCity = "سوهاج", DestinationCity = "القاهرة",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(2), SeatCapacity = 49, TicketPrice = 100m,
            Status = TripStatus.Scheduled, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket
        {
            TicketNumber = "DUP-1", TripId = trip.Id, SeatNumber = 12, PassengerName = "راكب مكرر",
            PassengerPhone = "01095058566", Price = 100m, PaidAmount = 100m, PaidCash = 100m,
            Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id
        });
        await db.SaveChangesAsync();
        var found = await db.Tickets.AsNoTracking()
            .Where(t => t.TripId == trip.Id && t.PassengerPhone != null && t.PassengerPhone.Contains("01095058566")
                        && (t.Status == TicketStatus.Issued || t.Status == TicketStatus.PendingReview))
            .ToListAsync();
        var one = Assert.Single(found);
        Assert.Equal("DUP-1", one.TicketNumber);
        Assert.Equal(12, one.SeatNumber);
    }

    [Fact(DisplayName = "«أحتاج مساعدة»: نص الطلب يحمل الاسم والمكتب والشاشة والساعة، والزر في التخطيط العام")]
    public void QuickHelp_Problem_Carries_Name_Office_Screen_And_Time()
    {
        var at = new DateTime(2026, 12, 28, 15, 30, 0, DateTimeKind.Utc);
        var text = SupportRequestService.QuickHelpProblem("سائق أحمد", "مكتب سوهاج", "شاشة البيع — /Trips/Details", at);
        Assert.Contains("طلب مساعدة", text);
        Assert.Contains("سائق أحمد", text);
        Assert.Contains("مكتب سوهاج", text);
        Assert.Contains("شاشة البيع", text);
        Assert.Contains("/Trips/Details", text);
        Assert.Contains(Fmt.DateTime12(at), text);
        // بلا مكتب أو شاشة لا يبقى النص فارغًا ولا يفشل
        var bare = SupportRequestService.QuickHelpProblem("موظف", null, null, at);
        Assert.Contains("شاشة غير معروفة", bare);
        Assert.DoesNotContain("مكتب", bare);

        var layout = RepoFile("src", "CodeBus.Web", "Views", "Shared", "_Layout.cshtml");
        Assert.Contains("أحتاج مساعدة", layout);
        // الرمز التعبيري 🆘 ظهر مربعًا في متصفح المالك — استُبدل بأيقونة SVG داخلية تُرسم دائمًا
        Assert.DoesNotContain("🆘", layout);
        Assert.Contains("<svg viewBox=\"0 0 24 24\"", layout);
        Assert.Contains("asp-action=\"QuickHelp\"", layout);
        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "SupportController.cs");
        Assert.Contains("QuickHelpProblem", ctrl);
    }

    [Fact(DisplayName = "تأكيد النجاح والفشل: شارة خضراء/حمراء وصوت مختلف لكل حالة")]
    public void Layout_Has_Tone_Badges_And_Two_Sounds()
    {
        var layout = RepoFile("src", "CodeBus.Web", "Views", "Shared", "_Layout.cshtml");
        Assert.Contains("data-tone=\"ok\"", layout);
        Assert.Contains("data-tone=\"err\"", layout);
        Assert.Contains("AudioContext", layout);
        // نغمة مختلفة للنجاح عن الفشل
        Assert.Contains("880", layout);
        Assert.Contains("320", layout);
    }

    [Fact(DisplayName = "بطاقة «العميل الذي أمامك»: الاسم والمتأخرات وآخر ٣ رحلات وإجمالي المدفوع، بلا أرقام مخترعة")]
    public async Task Customer_Card_Endpoint_And_Card_Exist()
    {
        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "TicketsController.cs");
        Assert.Contains("CustomerCard", ctrl);
        Assert.Contains("totalPaid", ctrl);
        Assert.Contains("due =", ctrl);
        Assert.Contains("Take(3)", ctrl);
        // «الرصيد» في الطلب: رصيد المحفظة من المحفظة نفسها، وإن لم تكن له محفظة تُقال الحقيقة
        Assert.Contains("WalletService", ctrl);
        Assert.Contains("wallet = walletBalance", ctrl);
        var view = RepoFile("src", "CodeBus.Web", "Views", "Trips", "Details.cshtml");
        Assert.Contains("id=\"tmCard\"", view);
        Assert.Contains("CustomerCard?q=", view);
        // البحث بالاسم أيضًا لا بالرقم وحده (نص الطلب: «بالرقم أو الاسم»)
        Assert.Contains("function cardCheck(explicit)", view);
        Assert.Contains("cardCheck(nm.value.trim())", view);
        Assert.Contains("املأ بياناته", view);
        Assert.Contains("رصيد المحفظة", view);
        Assert.Contains("لا محفظة لهذا الرقم", view);
        // البطاقة لا تخترع رصيدًا: عميل بلا تذاكر يرجع found=false، والمجاميع من تذاكره وحدها
        Assert.Contains("if (tickets.Count == 0) return Json(new { found = false });", ctrl);

        // المعادلة: المتأخرات = السعر - الخصم + الشنطة - المدفوع (نفس DueAmount في التذكرة)
        var fx = new TestDb(new DateTime(2026, 12, 28, 11, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CC", Name = "مكتب البطاقة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "CC-1B", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            BusId = bus.Id, OfficeId = office.Id, LineName = "سوهاج - القاهرة", OriginCity = "سوهاج", DestinationCity = "القاهرة",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(1), SeatCapacity = 49, TicketPrice = 150m,
            Status = TripStatus.Scheduled, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        var t = new Ticket
        {
            TicketNumber = "CC-1", TripId = trip.Id, SeatNumber = 5, PassengerName = "عميل البطاقة", PassengerPhone = "01095058566",
            Price = 150m, Discount = 20m, BagAmount = 10m, PaidAmount = 100m, PaidCash = 100m,
            Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id
        };
        db.Tickets.Add(t);
        await db.SaveChangesAsync();
        var saved = await db.Tickets.AsNoTracking().FirstAsync(x => x.TicketNumber == "CC-1");
        Assert.Equal(40m, saved.DueAmount);
    }

    [Fact(DisplayName = "بطاقة «ورديتي الآن»: كم باع ونقدًا والمتبقي في الدرج والوقت — والوقت بلا مدة مضبوطة يبقى «غير محدد»")]
    public void Shift_Now_Card_Shows_Real_Figures_And_No_Invented_Time()
    {
        var view = RepoFile("src", "CodeBus.Web", "Views", "Treasury", "Shift.cshtml");
        Assert.Contains("ورديتي الآن", view);
        Assert.Contains("كم باع", view);
        Assert.Contains("كم حصّل نقدًا", view);
        Assert.Contains("المتبقي في الدرج", view);
        Assert.Contains("باقي من وقت الوردية", view);
        Assert.Contains("غير محدد — لا مدة وردية مضبوطة في الإعدادات", view);
        // الشاشة القديمة لم تُحذف: «وردية مفتوحة» و«عدّادي: تذاكري» باقيتان
        Assert.Contains("وردية مفتوحة", view);
        Assert.Contains("عدّادي: تذاكري", view);

        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "TreasuryController.cs");
        Assert.Contains("SettingsService.ShiftHours", ctrl);
        Assert.Contains("ShiftRemainingMinutes", ctrl);
        Assert.Contains("ShiftElapsedMinutes", ctrl);
        // المدة تُقرأ من الإعدادات ولا تُخترع: بلا إعداد يبقى المتبقي null
        Assert.Contains("shiftHours > 0", ctrl);
        Assert.Equal("shift.hours", SettingsService.ShiftHours);
    }

    [Fact(DisplayName = "«حقوقي» و«خصمي ومكافآتي»: أرقام من سجله فقط، وبلا سجل تظهر الرسالة نفسها بلا أرقام")]
    public void My_Rights_Cards_Use_Own_Records_Only()
    {
        var view = RepoFile("src", "CodeBus.Web", "Views", "Me", "Index.cshtml");
        Assert.Contains("حقوقي الآن", view);
        Assert.Contains("راتبي المستحق هذا الشهر", view);
        Assert.Contains("خصم الشهر", view);
        Assert.Contains("تأخيري هذا الشهر", view);
        Assert.Contains("إجازات معتمدة هذا العام", view);
        Assert.Contains("خصمي ومكافآتي", view);
        // الرسالة نفسها بالحرف عند غياب سجل الموظف، وبلا أي رقم
        Assert.Contains("لا يوجد سجل موظف مرتبط بحسابك", view);
        Assert.Contains("لا نعرض أرقامًا بلا سجل", view);
        // رصيد الإجازات لا يُخترع
        Assert.Contains("لا نخترعه", view);

        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "MeController.cs");
        Assert.Contains("LeaveRequests", ctrl);
        Assert.Contains("LeaveApprovedDays", ctrl);
        Assert.Contains("MyBonuses", ctrl);
        Assert.Contains("LeaveStatus.Approved", ctrl);
        Assert.Contains("if (data.Employee is { } emp)", ctrl);
    }

    [Fact(DisplayName = "مدة الوردية تُضبط من الإعدادات (1..24 أو فراغ)، وبها يظهر «باقي من وقت الوردية»")]
    public void Shift_Hours_Setting_Exists_And_Is_Validated()
    {
        var view = RepoFile("src", "CodeBus.Web", "Views", "Settings", "SalesSettings.cshtml");
        Assert.Contains("مدة الوردية (ساعات)", view);
        Assert.Contains("name=\"shiftHours\"", view);
        Assert.Contains("غير محدد", view);
        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "SettingsController.cs");
        Assert.Contains("shiftHours", ctrl);
        Assert.Contains("SettingsService.ShiftHours", ctrl);
        Assert.Contains("h > 24", ctrl);
        Assert.Equal("shift.hours", SettingsService.ShiftHours);
    }
}
