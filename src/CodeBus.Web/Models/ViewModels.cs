using CodeBus.Core.Domain;
using CodeBus.Core.Services;

namespace CodeBus.Web.Models;

public sealed class LoginViewModel
{
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? ReturnUrl { get; set; }
}

public sealed class ChangePasswordViewModel
{
    public string CurrentPassword { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed class DashboardViewModel
{
    public int TodayTrips { get; init; }
    public int TodayTickets { get; init; }
    public decimal Balance { get; init; }
    public int ScheduledTrips { get; init; }
    public IReadOnlyList<Trip> Upcoming { get; init; } = Array.Empty<Trip>();
    public IReadOnlyDictionary<int, int> Sold { get; init; } = new Dictionary<int, int>();
    public IReadOnlyList<AuditLog> RecentAudit { get; init; } = Array.Empty<AuditLog>();
    public bool CanViewAudit { get; init; }
    public bool CanViewTreasury { get; init; }

    /// <summary>إيراد الشهر: مجموع أسعار التذاكر الصادرة هذا الشهر (بلا الملغاة).</summary>
    public decimal MonthRevenue { get; init; }

    /// <summary>مصروفات الشهر بلا الملغاة بقيد عكسي.</summary>
    public decimal MonthExpenses { get; init; }

    /// <summary>صافي الشهر = الإيراد − المصروفات.</summary>
    public decimal MonthNet => decimal.Round(MonthRevenue - MonthExpenses, 2);

    /// <summary>تذاكر عليها متبقٍ لم تُسدَّد بالكامل.</summary>
    public int DueTicketsCount { get; init; }
    public decimal DueTicketsTotal { get; init; }

    /// <summary>إلغاءات هذا الأسبوع لكل موظف (السبت بداية الأسبوع).</summary>
    public IReadOnlyList<(string Name, int Count)> WeeklyCancellations { get; init; } = Array.Empty<(string, int)>();
    public int CancelLimit { get; init; } = 5;
    public string WeekStartLabel { get; init; } = string.Empty;

    /// <summary>رحلات قادمة ومقاعد متاحة اليوم لدور الحجز.</summary>
    public int UpcomingCount { get; init; }
    public int AvailableSeatsToday { get; init; }
    public bool CanSeeCancellations { get; init; }

    /// <summary>تنبيهات انتهاء الرخص والتأمين (٣٠ يومًا).</summary>
    public IReadOnlyList<string> Alerts { get; init; } = Array.Empty<string>();

    // ===== لوحة التحكم بنسخة القديمة (٢١ ديسمبر) =====
    /// <summary>تاريخ اليوم بصيغة «الأحد 21/12/2026» كما في القديمة.</summary>
    public string TodayLabel { get; init; } = string.Empty;

    /// <summary>إجمالي مقاعد رحلات اليوم.</summary>
    public int TodaySeats { get; init; }

    /// <summary>المقاعد المباعة في رحلات اليوم.</summary>
    public int TodaySoldSeats { get; init; }

    /// <summary>إجمالي ما حُصِّل من تذاكر اليوم (المدفوع).</summary>
    public decimal TodayCollected { get; init; }

    /// <summary>تذاكر أُلغيت اليوم.</summary>
    public int TodayCancelled { get; init; }

    /// <summary>وارد الخزينة اليوم.</summary>
    public decimal TodayCashIn { get; init; }

    /// <summary>منصرف الخزينة اليوم.</summary>
    public decimal TodayCashOut { get; init; }

    /// <summary>مصروفات اليوم + وقود اليوم.</summary>
    public decimal TodayExpenses { get; init; }

    /// <summary>وقود اليوم وحده (أمر المالك ٢٩ ديسمبر: فصل المصروفات عن حركة الخزنة).</summary>
    public decimal TodayFuel { get; init; }

    /// <summary>مصروفات اليوم بلا وقود.</summary>
    public decimal TodayExpensesOnly { get; init; }

    /// <summary>عدد حركات الخزنة الداخلة اليوم.</summary>
    public int TodayCashInCount { get; init; }

    /// <summary>عدد حركات الخزنة الخارجة اليوم.</summary>
    public int TodayCashOutCount { get; init; }

    /// <summary>أنواع حركات الخزنة اليوم وعدد كل نوع (بيع، تحصيل، قيد عكسي…).</summary>
    public string TodayCashKinds { get; init; } = string.Empty;

    /// <summary>عدد سندات المصروفات اليوم.</summary>
    public int TodayExpenseCount { get; init; }

    /// <summary>عدد تعبئات الوقود اليوم.</summary>
    public int TodayFuelCount { get; init; }

    /// <summary>إيراد الشهر شامل الرحلات الخارجية المستحقة.</summary>
    public decimal MonthRevenueAll { get; init; }

    /// <summary>تكاليف الشهر (أجور ووقود ومصروفات الرحلات المستحقة).</summary>
    public decimal MonthCost { get; init; }

    /// <summary>ملخص الحجز لكل مجموعة مكاتب (الصعيد/القاهرة).</summary>
    public IReadOnlyList<GroupSummary> Groups { get; init; } = Array.Empty<GroupSummary>();

    /// <summary>تحصيل التذاكر آخر ٧ أيام (الأقدم أولًا).</summary>
    public IReadOnlyList<DayBar> Last7 { get; init; } = Array.Empty<DayBar>();

    /// <summary>إشغال اليوم بالنسبة المئوية.</summary>
    public int OccupancyPercent { get; init; }

    /// <summary>رحلات اليوم بجدولها.</summary>
    public IReadOnlyList<TripLine> TodayLines { get; init; } = Array.Empty<TripLine>();

    /// <summary>الرحلات القادمة (بعد اليوم) لأول ٦.</summary>
    public IReadOnlyList<TripLine> NextTrips { get; init; } = Array.Empty<TripLine>();

    /// <summary>رحلات خارجية مستحقة هذا الشهر.</summary>
    public int ExternalDueCount { get; init; }
    public decimal ExternalRevenue { get; init; }
    public decimal ExternalCost { get; init; }
    public bool CanSeeMoney { get; init; }

    /// <summary>مجموعات أزرار الحجز السريعة التي يراها هذا الدور (said/cairo).</summary>
    public IReadOnlyList<string> QuickGroups { get; init; } = Array.Empty<string>();
}

/// <summary>ملخص حجز مجموعة مكاتب في لوحة التحكم.</summary>
public sealed record GroupSummary(string Group, string Name, int Trips, int Sold, decimal Paid, decimal Due, int Cancelled, int Seats, int SoldSeats);

/// <summary>عمود في رسم تحصيل آخر ٧ أيام.</summary>
public sealed record DayBar(string DayName, decimal Value, bool IsToday);

/// <summary>سطر رحلة في جدول لوحة التحكم.</summary>
public sealed record TripLine(int Id, string DateLabel, string TimeLabel, string LineName, string BusNumber, string DriverName, int Sold, int Seats, string StatusLabel, string StatusClass, string GroupName = "—", string TreasuryState = "مفتوح", bool TreasuryClosed = false);

public sealed class TripsIndexViewModel
{
    public IReadOnlyList<Trip> Trips { get; init; } = Array.Empty<Trip>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public IReadOnlyDictionary<int, int> Sold { get; init; } = new Dictionary<int, int>();

    /// <summary>عدّاد تعليقات كل رحلة (أمر المالك ٢٩ ديسمبر).</summary>
    public IReadOnlyDictionary<int, int> CommentCounts { get; init; } = new Dictionary<int, int>();
    public string? Search { get; init; }

    // بطاقات الأرقام أعلى شاشة الرحلات — كما في النسخة القديمة.
    public int TodayTrips { get; init; }
    public int UpcomingCount { get; init; }
    public int TodaySeatsSold { get; init; }
    public int TodaySeatsTotal { get; init; }
    public int TodayOccupancyPercent => TodaySeatsTotal == 0 ? 0 : (int)Math.Round(TodaySeatsSold * 100.0 / TodaySeatsTotal);
    public bool ExternalOnly { get; init; }

    /// <summary>البند ٦٥: عرض الرحلات الخاصة فقط.</summary>
    public bool CharterOnly { get; init; }
    public string? Date { get; init; }
    public TripStatus? Status { get; init; }
    public bool CanCreate { get; init; }
    public string? Group { get; init; }
    public bool External { get; init; }
}

public sealed class TripDetailsViewModel
{
    public TripDetails Details { get; init; } = new();
    public BookSeatRequest Booking { get; init; } = new();
    public bool CanBook { get; init; }
    public bool CanCancel { get; init; }
    public bool CanChangeStatus { get; init; }
    public IReadOnlyList<CodeBus.Core.Services.HoldService.Hold> Holds { get; init; } = Array.Empty<CodeBus.Core.Services.HoldService.Hold>();
    /// <summary>حجوزات إلكترونية معلّقة على هذه الرحلة (قرار المالك ٣١ ديسمبر) — برتقالي بانتظار التأكيد.</summary>
    public IReadOnlyList<CodeBus.Core.Domain.OnlineBooking> OnlineHolds { get; init; } = Array.Empty<CodeBus.Core.Domain.OnlineBooking>();
    public TripCosts? Costs { get; init; }
    public IReadOnlyList<TripStaffLine> Staff { get; init; } = Array.Empty<TripStaffLine>();
    public bool CanSeeCosts { get; init; }
    public string CompanyPhone { get; init; } = "";
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();

    /// <summary>مجموعة كل محطة: said / cairo / فراغ — تُستخدم لفصل قائمتي الصعود والنزول.</summary>
    public IReadOnlyDictionary<int, string> StationGroups { get; init; } = new Dictionary<int, string>();

    /// <summary>محطات الصعود المسموحة لهذه الرحلة (أو كل المحطات إن لم تُحدَّد).</summary>
    public IReadOnlyList<Station> BoardOptions { get; init; } = Array.Empty<Station>();

    /// <summary>محطات النزول المسموحة لهذه الرحلة (أو كل المحطات إن لم تُحدَّد).</summary>
    public IReadOnlyList<Station> AlightOptions { get; init; } = Array.Empty<Station>();

    /// <summary>سوق المقاعد: الكراسي المفتوحة لمكاتب أخرى في هذه الرحلة (قرار المالك ٢٥ ديسمبر).</summary>
    public IReadOnlyList<CodeBus.Core.Domain.SeatDelegation> SeatDelegations { get; init; } = Array.Empty<CodeBus.Core.Domain.SeatDelegation>();
    public IReadOnlyList<CodeBus.Core.Domain.Office> SeatDelegationOffices { get; init; } = Array.Empty<CodeBus.Core.Domain.Office>();

    /// <summary>البند ٦: الركاب الذين صدرت لهم تذكرة قبل تغيير موعد الرحلة.</summary>
    public IReadOnlyList<CodeBus.Core.Services.ScheduleAffectedRow> ScheduleAffected { get; init; } = Array.Empty<CodeBus.Core.Services.ScheduleAffectedRow>();
}

public sealed class TripCreateViewModel
{
    public CreateTripRequest Request { get; init; } = new();

    /// <summary>مجموعة كل محطة: said / cairo / فراغ — لفصل قائمتي الصعود والنزول.</summary>
    public IReadOnlyDictionary<int, string> StationGroups { get; init; } = new Dictionary<int, string>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public IReadOnlyList<Bus> Buses { get; init; } = Array.Empty<Bus>();
    public IReadOnlyList<Driver> Drivers { get; init; } = Array.Empty<Driver>();
    public bool CanChooseOffice { get; init; }

    /// <summary>رقم الرحلة عند التعديل (0 عند الإنشاء).</summary>
    public int EditTripId { get; init; }

    public IReadOnlyList<Supervisor> Supervisors { get; init; } = Array.Empty<Supervisor>();

    /// <summary>صفوف توزيع المقاعد الحالية (مكتب/من/إلى) عند التعديل.</summary>
    public IReadOnlyList<(int OfficeId, int From, int To)> Alloc { get; init; } = Array.Empty<(int, int, int)>();

    /// <summary>المكاتب المشتركة المختارة حاليًا.</summary>
    public IReadOnlyList<int> SharedOffices { get; init; } = Array.Empty<int>();

    /// <summary>كل المحطات المتاحة للصعود والنزول.</summary>
    public IReadOnlyList<CodeBus.Core.Domain.Station> Stations { get; init; } = Array.Empty<CodeBus.Core.Domain.Station>();

    /// <summary>المحطات الوسيطة المحفوظة (اسم/وقت) بالترتيب.</summary>
    public IReadOnlyList<(string Name, string Time)> Intermediate { get; init; } = Array.Empty<(string, string)>();

    public IReadOnlyList<int> BoardStationIds { get; init; } = Array.Empty<int>();

    public IReadOnlyList<int> AlightStationIds { get; init; } = Array.Empty<int>();

    /// <summary>قوالب الخط المتاحة لهذا المكتب — تُملأ منها الحقول بضغطة (طلب main ٢٧ ديسمبر).</summary>
    public IReadOnlyList<CodeBus.Core.Services.LineTemplateView> LineTemplates { get; init; } = Array.Empty<CodeBus.Core.Services.LineTemplateView>();

    /// <summary>متوسط سعر التذكرة لكل خط — اقتراح بجانب خانة السعر، لا يُكتب تلقائيًا (طلب main ٢٧ ديسمبر).</summary>
    public IReadOnlyDictionary<string, decimal> PriceHints { get; init; } = new Dictionary<string, decimal>();
}

public sealed class TreasuryViewModel
{
    public TreasurySummary Summary { get; init; } = new();
    public CodeBus.Core.Services.ShiftService.Shift? CurrentShift { get; init; }
    public bool CanManageShift { get; init; }

    /// <summary>خصومات محافظ الركاب اليوم — قراءة فقط، لا حركة نقدية (قرار main ٢٦ ديسمبر).</summary>
    public decimal WalletDebitsToday { get; set; }
    public int WalletDebitsCount { get; set; }

    /// <summary>حركة الوردية المفتوحة: الداخل والخارج والمصروفات والصافي.</summary>
    public decimal ShiftIn { get; set; }
    public decimal ShiftOut { get; set; }
    public decimal ShiftExpenses { get; set; }
    public int ShiftExpenseCount { get; set; }
    public decimal ShiftNet { get; set; }

    /// <summary>عدّادي في الوردية المفتوحة: كم تذكرة أصدرتُ وكم حصّلتُ نقدًا (طلب المالك ٢٦ ديسمبر).</summary>
    public int MyShiftTickets { get; set; }
    public decimal MyShiftCash { get; set; }
    public decimal MyShiftTotal { get; set; }

    /// <summary>آخر وردية مقفلة لنفس الحساب — سطر «آخر وردية لك».</summary>
    public CodeBus.Core.Services.ShiftService.Shift? MyLastShift { get; set; }

    /// <summary>من «الداخل»: مال مستلم من مكاتب أخرى / من موظفين — يُعرض سطرًا مستقلًا داخل المتوقع.</summary>
    public decimal ShiftReceivedFromOffices { get; set; }
    public decimal ShiftReceivedFromEmployees { get; set; }
    public IReadOnlyList<TreasuryTransaction> Transactions { get; init; } = Array.Empty<TreasuryTransaction>();
    public bool CanAdd { get; init; }
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public IReadOnlyList<(Office Office, TreasurySummary Summary)> ByOffice { get; init; } = Array.Empty<(Office, TreasurySummary)>();

    /// <summary>تنقل يومي ورصيد أول المدة (القديمة: cashbox: اليوم السابق/التالي + رصيد أول اليوم).</summary>
    public string Day { get; init; } = "";
    public decimal OpeningBalance { get; init; }
    public decimal DayOpening { get; init; }
    public decimal DayIn { get; init; }
    public decimal DayOut { get; init; }
    public decimal DayClosing => DayOpening + DayIn - DayOut;
    public bool CanSetOpening { get; init; }

    /// <summary>سجل الورديات المقفلة مع عدد تذاكر كل وردية (القديمة: SH.list + figs.n).</summary>
    public IReadOnlyList<(CodeBus.Core.Services.ShiftService.Shift Shift, int Tickets)> ShiftHistory { get; init; }
        = Array.Empty<(CodeBus.Core.Services.ShiftService.Shift, int)>();
}

/// <summary>سطر تنبيه أسطول (القديمة: mtAlertCard): صيانة أو مستند أو مخزون قريب/متأخر.</summary>
public sealed record FleetAlertRow(string Kind, string Bus, string Item, string StateText, string DueText, bool Late);

/// <summary>نوع صيانة ومدته بالأيام ومدته بالكيلومترات (القديمة: settings.mtypes). الكيلومترات فارغة = يكتبها المالك.</summary>
public sealed record MaintTypeRow(string Name, int Days, int? Km = null);

/// <summary>سطر «إجراءات الصيانة» بعد حساب العدّاد (أمر المالك ٢٨ ديسمبر ٣:٣٩ م).</summary>
public sealed record MaintProcRow(int No, string Name, int Days, int? Km, DateTime? Last, int? DaysLeft,
    string? BusNumber, int? CurrentKm, int? NextKm, int? KmLeft, string Reason, bool KmLate, bool DayLate, bool KmBasisDays);

/// <summary>شاشة ضمان قطع الغيار (أمر المالك ٢٥ ديسمبر).</summary>
public sealed class PartWarrantyViewModel
{
    public IReadOnlyList<CodeBus.Core.Services.PartWarrantyService.UnderWarranty> UnderWarranty { get; init; }
        = Array.Empty<CodeBus.Core.Services.PartWarrantyService.UnderWarranty>();
    public IReadOnlyList<CodeBus.Core.Services.PartWarrantyService.Repeat> Repeats { get; init; }
        = Array.Empty<CodeBus.Core.Services.PartWarrantyService.Repeat>();
}

public sealed class FleetViewModel
{
    /// <summary>«مسؤول الصيانة»: يفتح شاشات الصيانة وحدها (أمر المالك ٢٨ ديسمبر).</summary>
    public bool CanManageMaint { get; init; }

    /// <summary>المالك: يرى أزرار الإخفاء/الإظهار (الإخفاء بدل الحذف).</summary>
    public bool IsOwner { get; init; }

    /// <summary>موعد أقرب رحلة مجدولة لكل حافلة — لحساب «التبليغ المبكر» (١٢ ساعة).</summary>
    public IReadOnlyDictionary<int, DateTime> NextTripByBus { get; set; } = new Dictionary<int, DateTime>();

    /// <summary>أسماء السائقين لربط البلاغ بسائقه.</summary>
    public IReadOnlyDictionary<int, string> DriverNames { get; set; } = new Dictionary<int, string>();

    /// <summary>أنواع الصيانة الظاهرة في النماذج والتنبيهات.</summary>
    public IReadOnlyList<MaintTypeRow> MaintTypes { get; set; } = Array.Empty<MaintTypeRow>();

    /// <summary>حد تنبيه الكيلومترات منذ آخر صيانة (القديمة: kmAlert).</summary>
    public int KmAlert { get; set; } = 5000;

    /// <summary>لتر سولار واحد = كم كيلومتر (القديمة: kmPerLiter).</summary>
    public int KmPerLitre { get; set; }

    /// <summary>التنبيه قبل انتهاء المستند بالأيام (القديمة: docAlertDays).</summary>
    public int DocAlertDays { get; set; } = 30;

    /// <summary>تنبيهات الصيانة والمستندات والمخزون القريبة أو المتأخرة.</summary>
    public IReadOnlyList<FleetAlertRow> Alerts { get; set; } = Array.Empty<FleetAlertRow>();
    public IReadOnlyList<Bus> Buses { get; init; } = Array.Empty<Bus>();
    public IReadOnlyList<Driver> Drivers { get; init; } = Array.Empty<Driver>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public IReadOnlyList<BusMaintenance> Maintenance { get; init; } = Array.Empty<BusMaintenance>();
    public IReadOnlyList<FuelLog> Fuel { get; init; } = Array.Empty<FuelLog>();

    /// <summary>استهلاك الوقود لكل حافلة: لتر لكل ١٠٠ كم من عدّاد الكيلومترات (فكرة المالك).</summary>
    public IReadOnlyList<FuelPer100Row> FuelPer100 { get; set; } = Array.Empty<FuelPer100Row>();
    public IReadOnlyList<Trip> Trips { get; init; } = Array.Empty<Trip>();
    public bool CanManage { get; init; }
    public string Tab { get; init; } = "buses";
    /// <summary>تذاكر الصيانة (البند ١٣) وتحليلاتها لكل مركبة.</summary>
    public IReadOnlyList<MaintenanceTicket> Tickets { get; set; } = Array.Empty<MaintenanceTicket>();
    public IReadOnlyList<MaintenanceTicketService.BusTicketSummary> TicketSummary { get; set; } = Array.Empty<MaintenanceTicketService.BusTicketSummary>();
    public IReadOnlyList<Part> Parts { get; set; } = Array.Empty<Part>();
    public string TicketFilter { get; set; } = "all";
    public int TicketsOpen { get; set; }
    public int TicketsClosed { get; set; }
    /// <summary>تذاكر صيانة «قيد العمل».</summary>
    public int TicketsInProgress { get; set; }
    /// <summary>أنواع الأعطال والفنيون (البند ١٦) — قوائم يديرها المالك/المدير.</summary>
    public IReadOnlyList<string> FaultTypes { get; set; } = Array.Empty<string>();
    public IReadOnlyList<TechnicianRow> Technicians { get; set; } = Array.Empty<TechnicianRow>();
    /// <summary>تقرير الأعطال بنوع العطل (البند ١٧).</summary>
    public IReadOnlyList<MaintenanceTicketService.FaultSummary> FaultSummary { get; set; } = Array.Empty<MaintenanceTicketService.FaultSummary>();
    /// <summary>لوحة الأسطول (البند ١٨): أرقام نظرة واحدة.</summary>
    public int RenewalsOpen { get; set; }
    public int DocAlerts { get; set; }
    public int MaintAlerts { get; set; }
    public int PartsAlerts { get; set; }
    public int BusesActive => Buses.Count(b => b.IsActive);
    public int AlertsLate => Alerts.Count(a => a.Late);

    public decimal MaintenanceCostOf(int busId) => Maintenance.Where(m => m.BusId == busId).Sum(m => m.Cost);
    public decimal FuelCostOf(int busId) => Fuel.Where(f => f.BusId == busId).Sum(f => f.Cost);
}

public sealed class TicketPrintViewModel
{
    public Ticket Ticket { get; init; } = new();
    public Trip Trip { get; init; } = new();
}

public sealed class FleetDocumentsViewModel
{
    public IReadOnlyList<FleetDocument> Documents { get; init; } = Array.Empty<FleetDocument>();
    public IReadOnlyList<Bus> Buses { get; init; } = Array.Empty<Bus>();
    public IReadOnlyList<Driver> Drivers { get; init; } = Array.Empty<Driver>();
    public bool CanManage { get; init; }
    /// <summary>«مسؤول الصيانة»: شاشات الصيانة وحدها.</summary>
    public bool CanManageMaint { get; init; }
    /// <summary>طلبات تجديد الرخص والتأمين (البند ٢٢).</summary>
    public IReadOnlyList<FleetRenewalRequest> Renewals { get; set; } = Array.Empty<FleetRenewalRequest>();
    /// <summary>مصروفات التراخيص والتأمين المسجّلة (البند ٢٠).</summary>
    public IReadOnlyList<Expense> LicenceExpenses { get; set; } = Array.Empty<Expense>();
    public decimal LicenceTotal => LicenceExpenses.Sum(e => e.Amount);
    /// <summary>وثائق التأمين وأقساطها (البند ٢١).</summary>
    public IReadOnlyList<FleetInsurancePolicy> Policies { get; set; } = Array.Empty<FleetInsurancePolicy>();
    public IReadOnlyList<(FleetInsuranceInstallment Inst, FleetInsurancePolicy Policy)> DueInstallments { get; set; }
        = Array.Empty<(FleetInsuranceInstallment, FleetInsurancePolicy)>();
    /// <summary>الحوادث والتعويضات (البند ٢٣).</summary>
    public IReadOnlyList<FleetAccident> Accidents { get; set; } = Array.Empty<FleetAccident>();
    /// <summary>موازنة التراخيص مقابل الفعلي (البند ٢٤).</summary>
    public LicenceBudgetService.Budget? LicenceBudget { get; set; }
    /// <summary>إعدادات التراخيص وأنواعها ومدد التنبيه (البند ٢٥).</summary>
    public LicenceSettingsService.Settings? LicenceSettings { get; set; }
    public IReadOnlyList<FleetDocument> LicenceExpiring { get; set; } = Array.Empty<FleetDocument>();

    public string OwnerName(FleetDocument d)
    {
        if (d.OwnerType == "bus")
        {
            var bus = Buses.FirstOrDefault(b => b.Id == d.OwnerId);
            return bus is null ? "حافلة محذوفة" : "حافلة " + bus.Number;
        }
        var driver = Drivers.FirstOrDefault(x => x.Id == d.OwnerId);
        return driver is null ? "سائق محذوف" : "سائق " + driver.FullName;
    }
}

public sealed class UsersViewModel
{
    public IReadOnlyList<AppUser> Users { get; init; } = Array.Empty<AppUser>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    /// <summary>معرّفات الحسابات التي ما زالت على كلمة المرور الافتراضية (لا تُعرض الكلمة نفسها في أي مكان).</summary>
    public IReadOnlyList<int> DefaultPasswordUserIds { get; init; } = Array.Empty<int>();

    /// <summary>موظفو السجل (للربط بحساب المستخدم): كل موظف ومن مربوط به.</summary>
    public IReadOnlyList<Supervisor> Supervisors { get; init; } = Array.Empty<Supervisor>();

    public IReadOnlyList<Employee> Employees { get; init; } = Array.Empty<Employee>();
}

public sealed class AddTreasuryEntryViewModel
{
    public int? OfficeId { get; set; }
    public LedgerDirection Direction { get; set; } = LedgerDirection.In;
    public decimal Amount { get; set; }
    // ثلاث خانات مبالغ لكل طريقة دفع (نقدي · محفظة · إنستاباي) — طلب المالك ٢٤ ديسمبر.
    public decimal Cash { get; set; }
    public decimal Wallet { get; set; }
    public decimal Insta { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>شاشة التحصيل: الموظفون، تحصيلاتهم، وآخر التحصيلات المسجلة.</summary>
public sealed class CollectionsViewModel
{
    public IReadOnlyList<EmployeeCollectionSummary> Summary { get; init; } = Array.Empty<EmployeeCollectionSummary>();
    public IReadOnlyList<EmployeeCollection> Recent { get; init; } = Array.Empty<EmployeeCollection>();
    public IReadOnlyList<Employee> Employees { get; init; } = Array.Empty<Employee>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public bool CanCollect { get; init; }
    public bool CanManageEmployees { get; init; }
    public decimal TotalCollected { get; init; }
    public int Count { get; init; }
}

/// <summary>شاشة المحاسبة: الميزان، المطابقة، القيود، وقفل الفترة.</summary>
public sealed class AccountingViewModel
{
    /// <summary>بداية ونهاية فترة ميزان المراجعة.</summary>
    public DateTime? TrialFrom { get; set; }
    public DateTime? TrialTo { get; set; }

    public TrialBalance TrialBalance { get; set; } = new(Array.Empty<TrialBalanceRow>(), 0m, 0m);
    public Reconciliation Reconciliation { get; init; } = new(0m, 0m, 0m, 0, 0);
    /// <summary>مطابقة كل خزينة على حدة (القديمة: V.recon).</summary>
    public IReadOnlyList<CodeBus.Core.Services.AccountingService.OfficeReconRow> ReconByOffice { get; set; }
        = Array.Empty<CodeBus.Core.Services.AccountingService.OfficeReconRow>();
    public decimal ReconBoxTotal { get; set; }
    public decimal ReconLedgerTotal { get; set; }
    public IReadOnlyList<JournalEntry> Entries { get; init; } = Array.Empty<JournalEntry>();
    public string? LockDate { get; init; }
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public bool CanAdd { get; init; }
    public bool CanLock { get; init; }
}

/// <summary>شاشة الحضور: سجلات اليوم والموظفون المتاحون للتسجيل.</summary>
public sealed class AttendanceViewModel
{
    public string Date { get; init; } = string.Empty;
    public IReadOnlyList<AttendanceRecord> Records { get; init; } = Array.Empty<AttendanceRecord>();
    public IReadOnlyList<Employee> Employees { get; init; } = Array.Empty<Employee>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public bool CanRegister { get; init; }

    /// <summary>لوحة اليوم: صف لكل موظف بحالته وتأخيره وخصمه (القديمة: V.att).</summary>
    public IReadOnlyList<AttendanceDayRow> Rows { get; init; } = Array.Empty<AttendanceDayRow>();
    public int PresentCount { get; init; }
    public int LateCount { get; init; }
    public int AbsentCount { get; init; }
    public int WaitingCount { get; init; }
    public decimal TodayDeduction { get; init; }

    /// <summary>إعدادات الخصم (القديمة: attCfgForm).</summary>
    public int Grace { get; init; } = 10;
    public decimal Rate { get; init; } = 1m;
    public decimal Cap { get; init; } = 120m;
    public string WorkDaysText { get; init; } = "الأحد، الاثنين، الثلاثاء، الأربعاء، الخميس، الجمعة، السبت";
    public string? FromDate { get; init; }
    /// <summary>وحدة الخصم: min = لكل دقيقة تأخير، hour = لكل ساعة تأخير (القديمة: att.unit).</summary>
    public string Unit { get; init; } = "min";
    /// <summary>بداية العمل الافتراضية (القديمة: att.start) بصيغة HH:MM.</summary>
    public string DefaultStart { get; init; } = "09:00";
    /// <summary>نهاية العمل الافتراضية (القديمة: att.end) بصيغة HH:MM.</summary>
    public string DefaultEnd { get; init; } = "01:00";
    /// <summary>أرقام أيام العمل المختارة 0=الأحد … 6=السبت.</summary>
    public IReadOnlyList<int> WorkDays { get; init; } = new[] { 0, 1, 2, 3, 4, 5, 6 };
    public string Tab { get; init; } = "day";
    public string Month { get; init; } = string.Empty;
    public IReadOnlyList<AttendanceMonthRow> MonthRows { get; init; } = Array.Empty<AttendanceMonthRow>();
}

public sealed class AttendanceDayRow
{
    public Employee Employee { get; init; } = new();
    public string Schedule { get; init; } = string.Empty;
    public DateTime? InUtc { get; init; }
    public DateTime? OutUtc { get; init; }
    public int LateMinutes { get; init; }
    public int EarlyMinutes { get; init; }
    public decimal Deduction { get; init; }
    public string Status { get; init; } = "wait";
    public string StatusText { get; init; } = "لم يسجل";
    public string BadgeClass { get; init; } = "badge-gray";
    public bool IsOff { get; init; }
}

public sealed class AttendanceMonthRow
{
    public Employee Employee { get; init; } = new();
    public string Schedule { get; init; } = string.Empty;
    public int PresentDays { get; init; }
    public int LateCount { get; init; }
    public int LateMinutes { get; init; }
    public int AbsentDays { get; init; }
    public int LeaveDays { get; init; }
    public decimal Deduction { get; init; }
}

/// <summary>شاشة مسح QR: الموظف الذي فُتح من الكارت.</summary>
public sealed class ScanViewModel
{
    public Employee? Employee { get; init; }
    public string Token { get; init; } = string.Empty;
}

/// <summary>شاشة المرتبات: التشغيلات وسطورها والسلف غير المخصومة.</summary>
public sealed class PayrollViewModel
{
    public IReadOnlyList<PayrollRun> Runs { get; init; } = Array.Empty<PayrollRun>();
    public IReadOnlyList<Employee> Employees { get; init; } = Array.Empty<Employee>();
    /// <summary>كل الموظفين (بمن فيهم المتوقف) لجدول شاشة القديمة.</summary>
    public IReadOnlyList<Employee> AllEmployees { get; init; } = Array.Empty<Employee>();
    public IReadOnlyDictionary<int, decimal> PaidByEmployee { get; init; } = new Dictionary<int, decimal>();
    public IReadOnlyDictionary<int, decimal> DraftByEmployee { get; init; } = new Dictionary<int, decimal>();
    public string MonthName { get; init; } = string.Empty;
    public string PeriodSelected { get; init; } = string.Empty;
    public IReadOnlyList<EmployeeAdvance> OpenAdvances { get; init; } = Array.Empty<EmployeeAdvance>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public string Period { get; init; } = string.Empty;
    public bool CanRun { get; init; }
    public bool CanApprove { get; init; }
    /// <summary>جدول المرتبات كما في القديمة: أساسي · بدلات · غياب · تأخير · خصم · تأمينات · سلف · صافي.</summary>
    public CodeBus.Core.Services.PayrollSheetService.Sheet? Sheet { get; init; }
}

/// <summary>شاشة المشرفين.</summary>
public sealed class SupervisorsViewModel
{
    public IReadOnlyList<Supervisor> Supervisors { get; init; } = Array.Empty<Supervisor>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public bool CanManage { get; init; }
}

/// <summary>شاشة النسخ الاحتياطي.</summary>
public sealed class BackupViewModel
{
    public IReadOnlyList<CodeBus.Core.Services.BackupService.BackupFile> Files { get; init; }
        = Array.Empty<CodeBus.Core.Services.BackupService.BackupFile>();
    public string Directory { get; init; } = string.Empty;

    /// <summary>حالة ربط Google Drive.</summary>
    public CodeBus.Core.Services.DriveBackupService.DriveStatus Drive { get; init; }
        = new(false, false, null, null, null);

    /// <summary>رابط العودة الذي يجب أن يكون مسجَّلًا في تطبيق OAuth.</summary>
    public string RedirectUri { get; init; } = string.Empty;

    /// <summary>حالة النسخة التلقائية اليومية.</summary>
    public CodeBus.Core.Services.AutoBackupService.AutoState Auto { get; init; }
        = new(null, null, 0, null, null, null);

    /// <summary>موعد النسخة التلقائية القادمة (UTC) — يُعرض بتوقيت القاهرة.</summary>
    public DateTime NextAutoUtc { get; init; }

    /// <summary>عدد النسخ التلقائية المحفوظة والحد الأقصى.</summary>
    public int AutoKept { get; init; }
    public int AutoKeepLimit { get; init; } = CodeBus.Core.Services.AutoBackupService.KeepAutomatic;
}

/// <summary>شاشة العملاء والمواقف.</summary>
public sealed class CustomersViewModel
{
    public IReadOnlyList<Customer> Customers { get; init; } = Array.Empty<Customer>();
    public IReadOnlyList<Station> Stations { get; init; } = Array.Empty<Station>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public string? Search { get; init; }
    public string Filter { get; init; } = "all";
    public IReadOnlyList<CustomerStat> Rows { get; init; } = Array.Empty<CustomerStat>();
    public int Total { get; init; }
    public int WithDue { get; init; }
    public decimal TotalDue { get; init; }
    public int Repeaters { get; init; }
    public int ActiveSubs { get; init; }
    public int SubsTripsLeft { get; init; }
    public int SubsExpiring { get; init; }
    public IReadOnlyList<CodeBus.Core.Domain.SubscriptionPackage> Packages { get; init; } = Array.Empty<CodeBus.Core.Domain.SubscriptionPackage>();
}

/// <summary>صف عميل في شاشة العملاء والمستحقات.</summary>
public sealed record CustomerStat(int Id, string Name, string Phone, string Station, string Subscription,
    int Trips, decimal Paid, decimal Due, string LastTrip);

/// <summary>شاشة المصروفات.</summary>
public sealed class ExpensesViewModel
{
    public IReadOnlyList<Expense> Expenses { get; init; } = Array.Empty<Expense>();
    public IReadOnlyList<(string Category, decimal Total, int Count)> ByCategory { get; init; }
        = Array.Empty<(string, decimal, int)>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public IReadOnlyList<Bus> Buses { get; init; } = Array.Empty<Bus>();
    /// <summary>أبعاد المصروف (الدفعة ب): السائق والورشة.</summary>
    public IReadOnlyList<Driver> Drivers { get; init; } = Array.Empty<Driver>();
    public IReadOnlyList<string> Workshops { get; init; } = Array.Empty<string>();
    /// <summary>رحلات اليوم والقريبة لربط المصروف بها (أمر المالك ٣٠ ديسمبر).</summary>
    public IReadOnlyList<CodeBus.Core.Domain.Trip> Trips { get; init; } = Array.Empty<CodeBus.Core.Domain.Trip>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public bool CanAdd { get; init; }
    public string[] Categories { get; init; } = Array.Empty<string>();
    public string? Category { get; init; }
}

/// <summary>شاشة الخطوط.</summary>
public sealed class RoutesViewModel
{
    public IReadOnlyList<CodeBus.Core.Services.RouteView> Routes { get; init; } = Array.Empty<CodeBus.Core.Services.RouteView>();

    /// <summary>البند ٢٨ (طلب المالك ٢٦ ديسمبر): سعر مقترح لكل خط من متوسط أسعار التذاكر المباعة آخر ٦٠ يومًا.</summary>
    public IReadOnlyDictionary<int, decimal> SuggestedFare { get; init; } = new Dictionary<int, decimal>();
    public IReadOnlyList<Station> Stations { get; init; } = Array.Empty<Station>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public int? OfficeId { get; init; }
    public bool CanManage { get; init; }

    /// <summary>موقع المحطة (رابط الخرائط) يعدّله المالك والمدير فقط.</summary>
    public bool CanEditStationMap { get; init; }

    /// <summary>محافظات مرتبة كما رتّبها المالك.</summary>
    public IReadOnlyList<string> Governorates { get; init; } = Array.Empty<string>();

    /// <summary>المحطات مجمّعة بالمحافظة بترتيبها.</summary>
    public IReadOnlyList<IGrouping<string, Station>> StationGroups { get; init; } = Array.Empty<IGrouping<string, Station>>();

    /// <summary>المحطات المستخدمة (لا تُحذف) ونص موضع الاستخدام.</summary>
    public IReadOnlyDictionary<int, string> StationUsage { get; init; } = new Dictionary<int, string>();

    /// <summary>عدد رحلات كل خط.</summary>
    public IReadOnlyDictionary<int, int> RouteTrips { get; init; } = new Dictionary<int, int>();

    /// <summary>وضع الشاشة: عادي، ترتيب المحطات (so)، ترتيب المحافظات (go)، تحديد متعدد (sel).</summary>
    public string Mode { get; init; } = "";
    public int TripsCount { get; init; }
}

/// <summary>لوحة المالك: مقارنة المكاتب وأفضل الخطوط وأوقات الذروة لشهر واحد.</summary>
public sealed class OwnerDashboardViewModel
{
    public string Month { get; init; } = "";
    public bool Allowed { get; init; }
    public int Trips { get; init; }
    public int Passengers { get; init; }
    public decimal Revenue { get; init; }
    public int Occupancy { get; init; }
    public IReadOnlyList<OwnerRow> Offices { get; init; } = Array.Empty<OwnerRow>();
    public IReadOnlyList<OwnerRow> Routes { get; init; } = Array.Empty<OwnerRow>();
    public IReadOnlyList<OwnerHour> Hours { get; init; } = Array.Empty<OwnerHour>();

    /// <summary>البند ١٤: توقع إيراد الشهر القادم (تقدير لا وعد).</summary>
    public CodeBus.Core.Services.RevenueForecastService.Forecast? Forecast { get; init; }

    /// <summary>البند ١٣: رحلات قريبة إشغالها أقل من الحدّ.</summary>
    public IReadOnlyList<CodeBus.Core.Services.WeakTripAlertService.WeakTrip> WeakTrips { get; init; }
        = Array.Empty<CodeBus.Core.Services.WeakTripAlertService.WeakTrip>();

    public int WeakPct { get; init; } = CodeBus.Core.Services.WeakTripAlertService.DefaultOccupancyPct;
    public int WeakHours { get; init; } = CodeBus.Core.Services.WeakTripAlertService.DefaultLeadHours;

    /// <summary>البند ١٦: بطاقات الرحلات ملوّنة بالحالة، وبطاقات الأرقام مقارنةً بالمتوسط.</summary>
    public IReadOnlyList<OwnerTripCard> TripCards { get; init; } = Array.Empty<OwnerTripCard>();
    public decimal AvgMonthlyRevenue { get; init; }
}

public sealed record OwnerTripCard(int Id, string Label, DateTime DepartureUtc, CodeBus.Core.Domain.TripStatus Status,
    int Sold, int Capacity)
{
    public int Occupancy => Capacity > 0 ? (int)Math.Round(Sold * 100.0 / Capacity) : 0;
}

public sealed record OwnerRow(string Name, int Trips, int Passengers, int Capacity, decimal Revenue)
{
    public int Occupancy => Capacity > 0 ? (int)Math.Round(Passengers * 100.0 / Capacity) : 0;
}

public sealed record OwnerHour(string Hour, int Passengers);

/// <summary>أسعار المحطات: سعر التذكرة من كل محطة على الخط.</summary>
public sealed class RouteFaresViewModel
{
    public IReadOnlyList<CodeBus.Core.Domain.Route> Routes { get; init; } = Array.Empty<CodeBus.Core.Domain.Route>();
    public CodeBus.Core.Domain.Route? Current { get; init; }
    public IReadOnlyList<Station> LineStations { get; init; } = Array.Empty<Station>();
    public IReadOnlyDictionary<int, decimal> Fares { get; init; } = new Dictionary<int, decimal>();
    public IReadOnlyDictionary<int, string> StationNames { get; init; } = new Dictionary<int, string>();
    public bool CanManage { get; init; }
    public string? Message { get; init; }
    public string? Error { get; init; }
}

/// <summary>شاشة قطع الغيار.</summary>
public sealed class PartsViewModel
{
    public IReadOnlyList<Part> Parts { get; init; } = Array.Empty<Part>();
    public IReadOnlyList<PartMove> Moves { get; init; } = Array.Empty<PartMove>();
    public bool CanManage { get; init; }
    /// <summary>«مسؤول الصيانة»: يفتح شاشات الصيانة والمخزون بلا صلاحية إدارة الأسطول الكاملة.</summary>
    public bool CanManageMaint { get; init; }
    public string Filter { get; init; } = "all";
    public string Query { get; init; } = "";
    public int TotalCount { get; init; }
    public int LowCount { get; init; }
    public decimal StockValue { get; init; }
    public decimal OutThisMonth { get; init; }
}

/// <summary>شاشة الشحنات.</summary>
public sealed class ShipmentsViewModel
{
    public IReadOnlyList<Shipment> Shipments { get; init; } = Array.Empty<Shipment>();
    public IReadOnlyList<Station> Stations { get; init; } = Array.Empty<Station>();
    public bool CanAdd { get; init; }

    /// <summary>رحلات قريبة لربط الشحنة بها (أمر المالك ٣٠ ديسمبر: الشحنات على الرحلات).</summary>
    public IReadOnlyList<CodeBus.Core.Domain.Trip> Trips { get; init; } = Array.Empty<CodeBus.Core.Domain.Trip>();
}

/// <summary>نموذج مخطط الحافلة: المقاعد والتذاكر والحجوزات المؤقتة وسعة الحافلة.</summary>
public sealed class BusMapViewModel
{
    public IReadOnlyList<SeatInfo> Seats { get; init; } = Array.Empty<SeatInfo>();
    public IReadOnlyList<Ticket> Tickets { get; init; } = Array.Empty<Ticket>();
    public IReadOnlyList<CodeBus.Core.Services.HoldService.Hold> Holds { get; init; } = Array.Empty<CodeBus.Core.Services.HoldService.Hold>();
    /// <summary>حجوزات إلكترونية معلّقة على هذه الرحلة (قرار المالك ٣١ ديسمبر) — برتقالي بانتظار التأكيد.</summary>
    public IReadOnlyList<CodeBus.Core.Domain.OnlineBooking> OnlineHolds { get; init; } = Array.Empty<CodeBus.Core.Domain.OnlineBooking>();
    public int Capacity { get; init; }

    /// <summary>رقم الرحلة: يجعل المقعد المتاح رابطًا يفتح البيع على المقعد نفسه (كما في القديمة).</summary>
    public int TripId { get; init; }

    /// <summary>هل البيع متاح في هذه الرحلة؟ إن لم يكن، لا يُضغط المقعد المتاح ويُكتب السبب.</summary>
    public bool CanBook { get; init; }

    /// <summary>
    /// وضع الصفحة العامة (أمر المالك ٣١ ديسمبر): نفس الخريطة بالحرف، لكن المقعد المتاح يُختار
    /// بزر راديو داخل النموذج بدل رابط البيع، والمحجوز لا يُضغط. لا تنسيق مختلف هنا.
    /// </summary>
    public bool PublicMode { get; init; }
}

/// <summary>شاشة «المقاعد المتاحة»: الرحلات القادمة ومخطط مقاعد كل رحلة.</summary>
public sealed class SeatsViewModel
{
    public IReadOnlyList<(Trip Trip, TripDetails Details)> Trips { get; init; } = Array.Empty<(Trip, TripDetails)>();
    public int TotalAvailable { get; init; }
}

/// <summary>شاشة جدول الرحلات الأسبوعي.</summary>
public sealed class ScheduleViewModel
{
    public IReadOnlyList<TripSchedule> Schedules { get; init; } = Array.Empty<TripSchedule>();
    public DateTime WeekStart { get; init; }
    public IReadOnlyList<Bus> Buses { get; init; } = Array.Empty<Bus>();
    public IReadOnlyList<Driver> Drivers { get; init; } = Array.Empty<Driver>();
    public IReadOnlyList<Office> Offices { get; init; } = Array.Empty<Office>();
    public IReadOnlyList<Supervisor> Supervisors { get; init; } = Array.Empty<Supervisor>();
    public bool CanEdit { get; init; }
    public int? OfficeId { get; init; }

    /// <summary>الجدول المفتوح للتعديل (طلب المالك: زر «تعديل» في القديمة).</summary>
    public int? EditId { get; init; }

    /// <summary>رحلات الأسبوع المولّدة من الجداول: (رقم الجدول، تاريخ اليوم) ← حالة الرحلة.</summary>
    public IReadOnlyDictionary<(int ScheduleId, string Day), TripStatus> WeekTrips { get; init; }
        = new Dictionary<(int, string), TripStatus>();
}

public sealed class SubscriptionsViewModel
{
    public IReadOnlyList<Subscription> Subscriptions { get; init; } = Array.Empty<Subscription>();
    public IReadOnlyList<SubscriptionPackage> Packages { get; init; } = Array.Empty<SubscriptionPackage>();
    public bool CanSell { get; init; }
    public bool CanFinance { get; init; }

    public string StatusOf(Subscription s) => s.Status == "refunded" ? "refunded"
        : s.Status == "cancelled" ? "cancelled"
        : s.EndDate.Date < DateTime.UtcNow.Date ? "expired"
        : s.TripsLeft <= 0 ? "used"
        : (s.EndDate.Date - DateTime.UtcNow.Date).Days <= 7 ? "soon" : "active";

    public int ActiveCount => Subscriptions.Count(s => StatusOf(s) is "active" or "soon");
    public int TripsLeft => Subscriptions.Where(s => StatusOf(s) is "active" or "soon").Sum(s => s.TripsLeft);
    public decimal SoldThisMonth => Subscriptions
        .Where(s => s.StartDate.Year == DateTime.UtcNow.Year && s.StartDate.Month == DateTime.UtcNow.Month)
        .Sum(s => s.Price);
    public int SoonCount => Subscriptions.Count(s => StatusOf(s) == "soon");
}

public sealed class GroupMessageViewModel
{
    public IReadOnlyList<Trip> Trips { get; init; } = Array.Empty<Trip>();
    public Trip? Selected { get; init; }
    public IReadOnlyList<Ticket> Passengers { get; init; } = Array.Empty<Ticket>();
    public string CompanyName { get; init; } = "كود باص";
    public string CompanyPhone { get; init; } = "";
    /// <summary>قالب رسالة التذكرة من الإعدادات (البند ٣٥).</summary>
    public string Template { get; init; } = "";
}

public sealed class MessageTemplatesViewModel
{
    public string Ticket { get; init; } = "";
    public string Trip { get; init; } = "";
    public string Invoice { get; init; } = "";
    public bool CanManage { get; init; }
}

public sealed class TrackingViewModel
{
    public IReadOnlyList<Trip> Trips { get; init; } = Array.Empty<Trip>();
    public Trip? Selected { get; init; }
    public TripLocation? Location { get; init; }
    public string State { get; init; } = "none";

    /// <summary>جهاز التتبّع المربوط بحافلة الرحلة (نفس محرّك eTrack) — المصدر الأول للموقع.</summary>
    public CodeBus.Core.Domain.TrackingDevice? Device { get; init; }
    public string DeviceState { get; init; } = "none";   // live | silent | none | provider_down

    /// <summary>حالة المصدر نفسه (أمر المالك ٢٨ ديسمبر): متوقف ⇒ لا نقول «الجهاز صامت».</summary>
    public bool ProviderDown { get; init; }
    public string? ProviderReason { get; init; }
    public DateTime? ProviderLastSyncUtc { get; init; }

    public string DeviceMapUrl
    {
        get
        {
            if (Device?.Latitude is null || Device.Longitude is null) return "";
            var lat0 = Device.Latitude.Value;
            var lng0 = Device.Longitude.Value;
            string N(double v) => v.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            // إطار حول النقطة (±٠٫٠١ درجة ≈ ١–٢ كم) — نفس صيغة خريطة مشاركة الهاتف في الشاشة نفسها.
            return $"https://www.openstreetmap.org/export/embed.html?bbox={N(lng0 - 0.01)}%2C{N(lat0 - 0.01)}%2C{N(lng0 + 0.01)}%2C{N(lat0 + 0.01)}&layer=mapnik&marker={N(lat0)}%2C{N(lng0)}";
        }
    }

    public string MapUrl
    {
        get
        {
            if (Location is null) return "";
            var lat = Location.Latitude.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            var lon = Location.Longitude.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            var d = 0.01.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            var lat1 = (Location.Latitude - 0.01).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            var lat2 = (Location.Latitude + 0.01).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            var lon1 = (Location.Longitude - 0.01).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            var lon2 = (Location.Longitude + 0.01).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
            return $"https://www.openstreetmap.org/export/embed.html?bbox={lon1}%2C{lat1}%2C{lon2}%2C{lat2}&layer=mapnik&marker={lat}%2C{lon}";
        }
    }
}


/// <summary>إعلان المحطة التالية: رحلات للاختيار ولوحة المحطات والركاب النازلين.</summary>
public sealed class StationBoardViewModel
{
    public IReadOnlyList<CodeBus.Core.Domain.Trip> Trips { get; init; } = Array.Empty<CodeBus.Core.Domain.Trip>();
    public CodeBus.Core.Domain.Trip? Trip { get; init; }
    public CodeBus.Core.Services.NextStationService.StationBoard? Board { get; init; }
}

/// <summary>كشف الركاب: رحلات للاختيار، وتذاكر الرحلة ومحجوزاتها الهاتفية.</summary>
/// <summary>سطر محطة في كشف الركاب: الصاعدون والنازلون والعدد على الحافلة بعدها.</summary>
public sealed record StationLoadRow(string Name, int Board, int Alight, int OnboardAfter, string? Time);

public sealed class ManifestViewModel
{
    public IReadOnlyList<CodeBus.Core.Domain.Trip> Trips { get; init; } = Array.Empty<CodeBus.Core.Domain.Trip>();
    public CodeBus.Core.Domain.Trip? Trip { get; init; }
    public IReadOnlyList<CodeBus.Core.Domain.Ticket> Tickets { get; init; } = Array.Empty<CodeBus.Core.Domain.Ticket>();
    public IReadOnlyList<CodeBus.Core.Services.HoldService.Hold> Holds { get; init; } = Array.Empty<CodeBus.Core.Services.HoldService.Hold>();
    /// <summary>حجوزات إلكترونية معلّقة على هذه الرحلة (قرار المالك ٣١ ديسمبر) — برتقالي بانتظار التأكيد.</summary>
    public IReadOnlyList<CodeBus.Core.Domain.OnlineBooking> OnlineHolds { get; init; } = Array.Empty<CodeBus.Core.Domain.OnlineBooking>();
    public int Seats { get; init; }
    public int SoldCount { get; init; }

    /// <summary>ركاب كل محطة (أمر المالك ٣٠ ديسمبر): الصاعدون والنازلون والعدد على الحافلة بعد كل موقف.</summary>
    public IReadOnlyList<StationLoadRow> StationLoads { get; init; } = Array.Empty<StationLoadRow>();

    /// <summary>تذاكر بلا محطتين — تُحسب من أول محطة إلى آخرها.</summary>
    public int WholeLineTickets { get; init; }

    /// <summary>أسماء المحطات لعرض «من محطة ← إلى محطة» في كشف الركاب.</summary>
    public IReadOnlyDictionary<int, string> StationNames { get; init; } = new Dictionary<int, string>();
}

/// <summary>شاشة التذكرة بشكل القديمة المتفق عليه: كل الحقول محسوبة مسبقًا في الخلفية.</summary>
public sealed class TicketScreenViewModel
{
    public CodeBus.Core.Domain.Ticket Ticket { get; init; } = new();
    public CodeBus.Core.Domain.Trip? Trip { get; init; }

    /// <summary>مكتب الإصدار («بواسطة»).</summary>
    public string OfficeName { get; init; } = "—";

    /// <summary>ما يُطبع في سطر «بواسطة»: «المدير» لبائع بلا مكتب مرتبط (مالك/مدير)، وإلا اسم المكتب.</summary>
    public string ByName { get; init; } = "—";

    public string BoardStationName { get; init; } = "—";
    public string AlightStationName { get; init; } = "—";

    /// <summary>رابط خرائط موقع محطة الصعود (فارغ = غير مسجَّل).</summary>
    public string? BoardMapUrl { get; init; }

    /// <summary>عدد تذاكر المجموعة غير الملغاة (المقاعد المباعة معًا).</summary>
    public int GroupCount { get; init; } = 1;

    /// <summary>أرقام مقاعد الحجز كاملة بترتيب تصاعدي، معزولة LTR حتى لا يقلبها العربي («4، 3»).</summary>
    public string GroupSeats { get; init; } = "";
    public decimal GroupPrice { get; init; }
    public decimal GroupPaid { get; init; }

    /// <summary>مقاس الورق المختار: a4 أو 80 أو 58 أو 50.</summary>
    public string Size { get; init; } = "a4";

    public string Badge => Ticket.Status == CodeBus.Core.Domain.TicketStatus.Cancelled
        ? "ملغاة"
        : Ticket.IsFree ? "مجاني"
        : Ticket.DueAmount > 0 ? "متبقي " + Fmt.Money(Ticket.DueAmount) : "مدفوعة";
}

/// <summary>دليل الحسابات: القائمة والحساب المُراد تعديله.</summary>
public sealed class AccountsViewModel
{
    public IReadOnlyList<CodeBus.Core.Domain.Account> Accounts { get; init; } = Array.Empty<CodeBus.Core.Domain.Account>();
    public CodeBus.Core.Domain.Account? Edit { get; init; }
}


/// <summary>صف في معاينة استيراد العملاء.</summary>
public sealed record ImportRow(int Line, string Name, string Phone, string? Note, string Status);

/// <summary>إعداد المحاسبة: بداية الدفاتر، الترحيل التلقائي، ربط الحسابات، والأرصدة الافتتاحية.</summary>
public sealed class AccountingSettingsViewModel
{
    public string? LockDate { get; init; }
    public bool AutoPost { get; init; }

    /// <summary>«إظهار القيود التجريبية في التقارير» (أمر المالك ٣٠ ديسمبر) — مطفأ افتراضيًا.</summary>
    public bool ShowTestEntries { get; init; }
    public string Cash { get; init; } = "";
    public string Ar { get; init; } = "";
    public string Revenue { get; init; } = "";
    public string Refund { get; init; } = "";
    public IReadOnlyList<CodeBus.Core.Domain.Account> Accounts { get; init; } = Array.Empty<CodeBus.Core.Domain.Account>();
    public IReadOnlyList<CodeBus.Core.Domain.Office> Offices { get; init; } = Array.Empty<CodeBus.Core.Domain.Office>();
    public IReadOnlyDictionary<int, string> OfficeCash { get; init; } = new Dictionary<int, string>();
    public bool HasOpening { get; init; }
    public decimal OpeningDebit { get; init; }
    public decimal OpeningCredit { get; init; }
    public bool CanManage { get; init; }
    public CodeBus.Core.Services.FiscalYearService.FiscalYearResult? Fiscal { get; init; }
}

/// <summary>شاشة «السنوات المالية» (أمر المالك ٢٩ ديسمبر: السنة تبدأ ١ يناير وتنتهي ٣١ ديسمبر).</summary>
public sealed class FiscalYearsViewModel
{
    public IReadOnlyList<CodeBus.Core.Services.FiscalYearService.FiscalYearResult> Years { get; init; }
        = Array.Empty<CodeBus.Core.Services.FiscalYearService.FiscalYearResult>();
    public string? LockDate { get; init; }
    public bool CanManage { get; init; }
    public int FirstYear { get; init; }
    public int CurrentYear { get; init; }
}

/// <summary>تقرير الموظفين: تذاكر وحصيلة كل موظف حجز في فترة.</summary>
public sealed class StaffTripBlock
{
    public int TripId { get; init; }
    public string LineName { get; init; } = string.Empty;
    public DateTime DepartureAtUtc { get; init; }
    public IReadOnlyList<CodeBus.Core.Services.StaffReportRow> Rows { get; init; } = Array.Empty<CodeBus.Core.Services.StaffReportRow>();
}

public sealed class StaffReportViewModel
{
    public string Mode { get; init; } = "day";
    public int? TripId { get; init; }
    public IReadOnlyList<CodeBus.Core.Domain.Trip> Trips { get; init; } = Array.Empty<CodeBus.Core.Domain.Trip>();
    public IReadOnlyList<CodeBus.Core.Services.StaffReportRow> Rows { get; init; } = Array.Empty<CodeBus.Core.Services.StaffReportRow>();
    public int TicketCount { get; init; }
    public int TripCount { get; init; }
    public decimal Due { get; init; }
    public decimal Collected { get; init; }
    public decimal Remitted { get; init; }
    public bool HasPayMethodData { get; init; }
    public IReadOnlyDictionary<string, decimal> ByMethod { get; init; } = new Dictionary<string, decimal>();
    /// <summary>تفصيل كل رحلة على حدة (القديمة: per في V.staff).</summary>
    public IReadOnlyList<StaffTripBlock> PerTrip { get; init; } = Array.Empty<StaffTripBlock>();
}

/// <summary>شاشة القوائم المالية: الدخل والميزانية والتدفق النقدي وأعمار الديون من القيود المرحّلة.</summary>
public sealed class StatementsViewModel
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public FinancialStatementsService.IncomeStatement Income { get; set; } = default!;
    public FinancialStatementsService.BalanceSheet Balance { get; set; } = default!;
    public FinancialStatementsService.CashFlow Cash { get; set; } = default!;
    public FinancialStatementsService.Ageing Ageing { get; set; } = default!;
    public IReadOnlyList<FinancialStatementsService.CostCenterRow> CostCenters { get; set; } = Array.Empty<FinancialStatementsService.CostCenterRow>();
}

/// <summary>شاشة الموافقات: تبويبات بعدّادات وجدول طلبات وأعمدة إجراءات.</summary>
public sealed class ApprovalsViewModel
{
    public string Tab { get; init; } = "all";
    public CodeBus.Core.Services.ApprovalService.Counters Counters { get; init; } = new(0, 0, 0, 0, 0);
    public IReadOnlyList<CodeBus.Core.Services.ApprovalService.ApprovalRow> Rows { get; init; } =
        Array.Empty<CodeBus.Core.Services.ApprovalService.ApprovalRow>();
    public IReadOnlyList<CodeBus.Core.Domain.Office> Offices { get; init; } = Array.Empty<CodeBus.Core.Domain.Office>();
    public int? OfficeId { get; init; }
    public bool CanApprove { get; init; }
}

/// <summary>بوابة الموظف الذاتية: بيانات الموظف وطلباته ومرتبه وحضوره ووردياته.</summary>
public sealed class EmployeePortalViewModel
{
    public string Tab { get; init; } = "today";
    public CodeBus.Core.Services.EmployeePortalService.PortalData Data { get; init; } = default!;
    public IReadOnlyList<CodeBus.Core.Services.ApprovalService.ApprovalRow> MyRequests { get; init; } =
        Array.Empty<CodeBus.Core.Services.ApprovalService.ApprovalRow>();
}

/// <summary>طلبات إلغاء الحجز المدفوع: تبويبات بعدّادات وجدول قرارات وصرف.</summary>
public sealed class CancellationsViewModel
{
    public string Tab { get; init; } = "approval";
    public CodeBus.Core.Services.CancellationService.Counters Counters { get; init; } = new(0, 0, 0, 0, 0);
    public IReadOnlyList<CodeBus.Core.Domain.CancellationRequest> Rows { get; init; } =
        Array.Empty<CodeBus.Core.Domain.CancellationRequest>();
    public bool NeedsApproval { get; init; }
    public bool CanManage { get; init; }
    public IReadOnlyList<CodeBus.Core.Domain.Employee> Employees { get; init; } = Array.Empty<CodeBus.Core.Domain.Employee>();
}

/// <summary>خزينة الموظفين: «عند الموظفين» من التقسيم + يومية الموظف المختار.</summary>
public sealed class EmployeeTreasuryViewModel
{
    public IReadOnlyList<CodeBus.Core.Services.EmployeeTreasuryService.HolderRow> Rows { get; init; } =
        Array.Empty<CodeBus.Core.Services.EmployeeTreasuryService.HolderRow>();
    public CodeBus.Core.Services.EmployeeTreasuryService.EmployeeDay? Day { get; init; }
    public string Date { get; init; } = "";
    public IReadOnlyList<CodeBus.Core.Domain.Office> Offices { get; init; } = Array.Empty<CodeBus.Core.Domain.Office>();
    public int? OfficeId { get; init; }
    public bool CanDeliver { get; init; }
    /// <summary>سجل العهد وطلبات تسويتها (البند ٢٨).</summary>
    public IReadOnlyList<CodeBus.Core.Services.CustodyRegisterService.Row> Custody { get; init; }
        = Array.Empty<CodeBus.Core.Services.CustodyRegisterService.Row>();
}

/// <summary>لوحة حركة تشغيل اليوم: مؤشرات وجدول رحلات وإجراءات.</summary>
/// <summary>سطر شاشة الانطلاق (أمر المالك ٣٠ ديسمبر): رحلة قادمة من محطة بعينها.</summary>
public sealed record DepartureRow(int TripId, string Time, string LineName, string BusNumber, string BoardStation,
    string? BoardTime, int Free, string Status);

/// <summary>شاشة الانطلاق في المحطة: الرحلات القادمة وبوابة الصعود، للراكب الواقف.</summary>
public sealed class DeparturesViewModel
{
    public IReadOnlyList<DepartureRow> Rows { get; init; } = Array.Empty<DepartureRow>();
    public IReadOnlyList<(int Id, string Name)> Stations { get; init; } = Array.Empty<(int, string)>();
    public int? StationId { get; init; }
    public string Day { get; init; } = "";
}

public sealed class OperationsBoardViewModel
{
    public CodeBus.Core.Services.OperationsService.Board Board { get; init; } = default!;
    public CodeBus.Core.Services.OperationsService.Roster Roster { get; init; } = default!;
    public bool CanAct { get; init; }
}

/// <summary>سندات القبض والصرف (البند ٢٧).</summary>
public sealed class VouchersViewModel
{
    public IReadOnlyList<CodeBus.Core.Services.VoucherService.VoucherRow> Rows { get; init; }
        = Array.Empty<CodeBus.Core.Services.VoucherService.VoucherRow>();
    public IReadOnlyList<CashBox> Boxes { get; init; } = Array.Empty<CashBox>();
    public bool CanManage { get; init; }
    public string[] ExpenseCategories { get; init; } = Array.Empty<string>();
}

/// <summary>فني صيانة: اسم وهاتف (اختياري) — البند ١٦.</summary>
public sealed record TechnicianRow(string Name, string Phone);

/// <summary>صف استهلاك حافلة: اللترات والمسافة والمعدل العام ومعدل آخر فترة وتنبيه التجاوز.</summary>
public sealed record FuelPer100Row(string Bus, decimal Litres, int Km, decimal Per100, decimal? LastPer100, bool Alert);

/// <summary>شاشة الرحلات الخارجية المستقلة (أمر المالك ٢٧ ديسمبر): قائمتها وبياناتها وحدها.</summary>
public sealed class ExternalTripsViewModel
{
    public IReadOnlyList<CodeBus.Core.Domain.Trip> Trips { get; init; } = Array.Empty<CodeBus.Core.Domain.Trip>();
    public IReadOnlyDictionary<int, int> Sold { get; init; } = new Dictionary<int, int>();
    public IReadOnlyDictionary<int, CodeBus.Core.Services.TripCosts> Costs { get; init; } = new Dictionary<int, CodeBus.Core.Services.TripCosts>();
    public IReadOnlyList<CodeBus.Core.Domain.Office> Offices { get; init; } = Array.Empty<CodeBus.Core.Domain.Office>();
    public int? OfficeId { get; init; }
    public bool CanChooseOffice { get; init; }
    public string? Search { get; init; }
    public CodeBus.Core.Domain.TripStatus? Status { get; init; }
    public bool CanCreate { get; init; }

    public decimal TotalRevenue => Costs.Values.Sum(c => c.Revenue);
    public decimal TotalCost => Costs.Values.Sum(c => c.TotalCost);
    public decimal TotalNet => TotalRevenue - TotalCost;
}

/// <summary>نموذج إنشاء رحلة خارجية مستقلة (أمر المالك ٢٧ ديسمبر): خانات الرحلة الخارجية وحدها.</summary>
public sealed class ExternalTripCreateRequest
{
    public string? ClientName { get; set; }
    public string? ClientPhone { get; set; }
    public string? ContractNo { get; set; }
    public string? OriginCity { get; set; }
    public string? DestinationCity { get; set; }
    public int? BusId { get; set; }
    public int? DriverId { get; set; }
    public int? SupervisorId { get; set; }
    public bool RoundTrip { get; set; }
    public string? Date { get; set; }
    public string? Time { get; set; }
    public int DurationMinutes { get; set; } = 240;
    public decimal DistanceKm { get; set; }
    public decimal ConsumptionL100 { get; set; }
    public decimal DieselPrice { get; set; }
    public decimal DriverPay { get; set; }
    public decimal SupervisorPay { get; set; }
    public decimal Tip { get; set; }
    public decimal Cards { get; set; }
    public decimal AgentCommission { get; set; }
    public decimal OtherCost { get; set; }
    public decimal Deposit { get; set; }
    public int StayNights { get; set; }
    public decimal DriverLodging { get; set; }
    public decimal SupervisorLodging { get; set; }
    public decimal Parking { get; set; }
    public decimal Gates { get; set; }
    public decimal Permits { get; set; }
    public decimal WaitHours { get; set; }
    public decimal WaitRate { get; set; }
    public decimal MarginPercent { get; set; } = 20;
    public decimal? SalePrice { get; set; }
    public string? Notes { get; set; }
}

public sealed class ExternalTripCreateViewModel
{
    public IReadOnlyList<CodeBus.Core.Domain.Bus> Buses { get; init; } = Array.Empty<CodeBus.Core.Domain.Bus>();
    public IReadOnlyList<CodeBus.Core.Domain.Driver> Drivers { get; init; } = Array.Empty<CodeBus.Core.Domain.Driver>();
    public IReadOnlyList<CodeBus.Core.Domain.Supervisor> Supervisors { get; init; } = Array.Empty<CodeBus.Core.Domain.Supervisor>();
    public int? OfficeId { get; init; }
    public string OfficeName { get; init; } = "—";
    public string Date { get; init; } = string.Empty;
    public string Time { get; init; } = "08:00";
}

/// <summary>بند ٤٩ (بروفايل الراكب): تاريخ العميل كله وتفضيلاته في شاشة واحدة — قراءة فقط.</summary>
public sealed class PassengerProfileViewModel
{
    public CodeBus.Core.Domain.Customer Customer { get; init; } = new();
    public int Trips { get; init; }
    public decimal Paid { get; init; }
    public decimal Due { get; init; }
    public int Cancelled { get; init; }
    public int NoShow { get; init; }
    public int Points { get; init; }
    public string CustomerSince { get; init; } = "—";
    /// <summary>تفضيلات مستخرجة من تذاكره فعلًا (لا تُكتب بيد): الخط والمقعد والمحطة وطريقة الدفع.</summary>
    public IReadOnlyList<(string Label, string Value)> Preferences { get; init; } = Array.Empty<(string, string)>();
    public IReadOnlyList<PassengerTripRow> Upcoming { get; init; } = Array.Empty<PassengerTripRow>();
    public IReadOnlyList<PassengerTripRow> History { get; init; } = Array.Empty<PassengerTripRow>();
}

/// <summary>سطر رحلة في بروفايل الراكب.</summary>
public sealed record PassengerTripRow(int TicketId, string TicketNumber, string Departure, string Line,
    string FromTo, int Seat, decimal Price, decimal Paid, decimal Due, string Status, string Office);
