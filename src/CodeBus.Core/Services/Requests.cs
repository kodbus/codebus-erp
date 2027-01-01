using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

public sealed class CreateTripRequest
{
    public string LineName { get; set; } = string.Empty;
    public string OriginCity { get; set; } = string.Empty;
    public string DestinationCity { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;   // yyyy-MM-dd بتوقيت القاهرة
    public string Time { get; set; } = string.Empty;   // HH:mm بتوقيت القاهرة
    public string BusNumber { get; set; } = string.Empty;
    public int SeatCapacity { get; set; } = 49;
    public decimal TicketPrice { get; set; }
    public string? Notes { get; set; }
    public int? OfficeId { get; set; }
    public int? BusId { get; set; }
    public int? DriverId { get; set; }
    public int DurationMinutes { get; set; } = 180;

    /// <summary>رحلة خارجية.</summary>
    public bool IsExternal { get; set; }

    /// <summary>البند ٦٥: رحلة خاصة (charter) — لا تُعرض في الحجز العام.</summary>
    public bool IsCharter { get; set; }
    public string? CharterEntity { get; set; }

    /// <summary>مشرف الرحلة (اختياري).</summary>
    public int? SupervisorId { get; set; }

    /// <summary>أجر السائق المتفق عليه لهذه الرحلة.</summary>
    public decimal DriverPay { get; set; }

    /// <summary>أجر أو بدل المشرف.</summary>
    public decimal SupervisorPay { get; set; }

    /// <summary>رحلة خارجية: ذهاب وعودة (اختيار المالك ٢٧ ديسمبر). false = ذهاب فقط.</summary>
    public bool ExtRoundTrip { get; set; }

    /// <summary>رحلة خارجية: عمولة وكيل تُضاف إلى التكلفة الفعلية.</summary>
    public decimal? ExtAgentCommission { get; set; }

    /// <summary>رحلة خارجية: هامش الربح ٪ المستخدم في اقتراح سعر البيع.</summary>
    public decimal? ExtMarginPercent { get; set; }

    /// <summary>رحلة خارجية: سعر بيع الرحلة كاملة (لا مقعد).</summary>
    public decimal? ExtSalePrice { get; set; }

    /// <summary>الجهة المتعاقدة في الرحلة الخارجية.</summary>
    public string? ExtClientName { get; set; }
    public string? ExtClientPhone { get; set; }
    public string? ExtContractNo { get; set; }
    public decimal? ExtDeposit { get; set; }
    public int? ExtStayNights { get; set; }
    public decimal? ExtDriverLodging { get; set; }
    public decimal? ExtSupervisorLodging { get; set; }
    public decimal? ExtParking { get; set; }
    public decimal? ExtGates { get; set; }
    public decimal? ExtPermits { get; set; }
    public decimal? ExtWaitHours { get; set; }
    public decimal? ExtWaitRate { get; set; }

    /// <summary>صفوف توزيع المقاعد بين المكاتب: المكاتب ومن/إلى (متوازية).</summary>
    public string[]? AllocOffice { get; set; }
    public string[]? AllocFrom { get; set; }
    public string[]? AllocTo { get; set; }

    /// <summary>المكاتب المشتركة المختارة.</summary>
    public string[]? SharedOffice { get; set; }
    /// <summary>أسماء المحطات الوسيطة بالترتيب.</summary>
    public string[]? IntermediateName { get; set; }
    /// <summary>أوقات المحطات الوسيطة التقريبية بالترتيب.</summary>
    public string[]? IntermediateTime { get; set; }
    public int[]? BoardStation { get; set; }

    /// <summary>التكرار: عدد الرحلات مع رحلة هذا اليوم (١ = بلا تكرار) — كما في القديمة.</summary>
    public int RepeatCount { get; set; } = 1;

    /// <summary>نمط التكرار: 1 كل يوم، 2 يوم بعد يوم، 3 كل ٣ أيام، 7 أسبوعيًا، custom أيام محددة.</summary>
    public string? RepeatMode { get; set; }

    /// <summary>أيام محددة عند اختيار «أيام محددة» (yyyy-MM-dd).</summary>
    public string[]? RepeatDates { get; set; }
    public int[]? AlightStation { get; set; }
}

public sealed class BookSeatRequest
{
    public int TripId { get; set; }

    /// <summary>وقت الإصدار الأصلي للحجز الذي جرى بلا اتصال (مواصفة المالك ٢٦ ديسمبر) — يُسجَّل بدل وقت المزامنة.</summary>
    public DateTime? IssuedAtUtc { get; set; }

    /// <summary>المبلغ المدفوع الآن؛ إن كان أقل من السعر يبقى الباقي متبقيًا على الراكب.</summary>
    public decimal? PaidAmount { get; set; }

    /// <summary>موافقة المدير على خصم فوق السقف (اختياري) — تُستهلك مرة واحدة لهذه العملية.</summary>
    public int? ApprovalId { get; set; }

    /// <summary>المبلغ المدفوع من رصيد محفظة الراكب (طلب المالك ٢٦ ديسمبر) — يُخصم من المحفظة مع الحجز.</summary>
    public decimal? PaidFromWallet { get; set; }

    /// <summary>سبب الخصم (أمر المالك ٢٨ ديسمبر) — إلزامي عند أي خصم، من قائمة جاهزة أو نص حر عند «أخرى».</summary>
    public string? DiscountReason { get; set; }

    /// <summary>البند ٦٦: كود الكوبون المُدخل عند البيع (اختياري).</summary>
    public string? CouponCode { get; set; }

    /// <summary>
    /// أمر المالك ٣٠ ديسمبر: تجاوز حدّ ائتمان الوكيل عند البيع. **للمالك وحده**، ويُسجَّل في التدقيق.
    /// يُرسَل فقط بعد أن يرفض النظام البيع برسالة تُظهر الحد والرصيد والمطلوب والفرق.
    /// </summary>
    public bool AllowOverCredit { get; set; }

    /// <summary>تذكرة عائلة/سيدة: شرط بيع المقاعد المحجوزة للعائلات عندما يفعّل المالك الخيار على الرحلة.</summary>
    public bool ForFamily { get; set; }

    /// <summary>وقت التحرك من المحطة لهذه التذكرة (HH:mm) — القديمة: s_bt. فارغ يعني وقت الرحلة.</summary>
    public string? BoardingTime { get; set; }

    /// <summary>المدفوع نقدًا الآن (طلب المالك: خانة لكل طريقة دفع).</summary>
    public decimal? PaidCash { get; set; }

    /// <summary>المدفوع محفظة إلكترونية الآن.</summary>
    public decimal? PaidWallet { get; set; }

    /// <summary>المدفوع إنستاباي الآن.</summary>
    public decimal? PaidInsta { get; set; }

    /// <summary>المدفوع من اشتراك الآن (صفر حتى تُفعَّل أسعار الاشتراك).</summary>
    public decimal? PaidSub { get; set; }

    /// <summary>الخزنة التي يدخلها المال (طلب المالك ٢٤ ديسمبر: خزائن متعددة). فارغة = خزنة المكتب.</summary>
    public int? CashBoxId { get; set; }

    /// <summary>تذكرة مجانية: السعر والمدفوع صفر، وبلا حركة خزينة ولا قيد مالي.</summary>
    public bool IsFree { get; set; }

    /// <summary>المبلغ المحصّل للشنط — يُضاف إلى الإجمالي.</summary>
    public decimal BagAmount { get; set; }

    /// <summary>الوكيل الذي تُنسب إليه التذكرة (عمولة ثابتة لكل تذكرة) — فارغ يعني بلا وكيل.</summary>
    public int? AgentId { get; set; }

    /// <summary>آخر ٤ أرقام من رقم المحوِّل.</summary>
    public string? WalletLast4 { get; set; }

    /// <summary>الراكب بنت (لون المقعد بمبي).</summary>
    public bool IsFemale { get; set; }
    public int SeatNumber { get; set; }
    public string PassengerName { get; set; } = string.Empty;
    public string? PassengerPhone { get; set; }

    /// <summary>محطة الصعود المختارة (اختياري).</summary>
    public int? BoardStationId { get; set; }

    /// <summary>محطة النزول المختارة (اختياري).</summary>
    public int? AlightStationId { get; set; }

    /// <summary>عدد الشنط (تكتات) — القديمة: s_bags.</summary>
    public int Bags { get; set; }

    /// <summary>عدد التذاكر المطلوبة (القديمة: s_cnt).</summary>
    public int Count { get; set; } = 1;

    /// <summary>أرقام المقاعد في عملية بيع واحدة، مفصولة بفاصلة (القديمة: خانات المقاعد بعدد التذاكر).</summary>
    public string? SeatList { get; set; }

    /// <summary>سعر التذكرة المعدَّل يدويًا (القديمة: s_pr — للمحاسب والمدير فقط).</summary>
    public decimal? Price { get; set; }

    /// <summary>الخصم على إجمالي العملية بالجنيه (القديمة: s_disc).</summary>
    public decimal Discount { get; set; }

    /// <summary>طريقة الدفع: cash / wallet / insta / sub (القديمة: s_pm).</summary>
    public string? PayMethod { get; set; }

    /// <summary>ملاحظة على التذكرة (القديمة: s_nt).</summary>
    public string? Note { get; set; }

    /// <summary>مجموعة الحجز عند بيع عدة تذاكر في عملية واحدة.</summary>
    public string? Group { get; set; }
}

public sealed class TripQuery
{
    public string? Search { get; set; }
    public int? OfficeId { get; set; }
    public TripStatus? Status { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    /// <summary>مجموعة المكتب: said أو cairo.</summary>
    public string? Group { get; set; }

    /// <summary>تصفية الرحلات الخارجية فقط.</summary>
    public bool? External { get; set; }

    /// <summary>البند ٦٥: تصفية الرحلات الخاصة فقط.</summary>
    public bool? Charter { get; set; }
    public int Take { get; set; } = 200;
}

public sealed record SeatInfo(int Number, bool IsTaken, string? PassengerName, int? TicketId, string? Segment = null, int? OfficeId = null);

public sealed class TripDetails
{
    public Trip Trip { get; init; } = new();
    public IReadOnlyList<SeatInfo> Seats { get; init; } = Array.Empty<SeatInfo>();
    public IReadOnlyList<Ticket> Tickets { get; init; } = Array.Empty<Ticket>();
    public int SoldCount { get; init; }
    public int AvailableSeats { get; init; }
    public decimal Revenue { get; init; }

    /// <summary>إيراد شحنات هذه الرحلة (أمر المالك ٣٠ ديسمبر) — سطر مستقل لا يُدمج في إيراد التذاكر.</summary>
    public decimal ShipmentRevenue { get; init; }

    /// <summary>عدد شحنات الرحلة.</summary>
    public int ShipmentCount { get; init; }
}

public sealed class CreateUserRequest
{
    public string UserName { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;

    /// <summary>البريد الإلكتروني للدخول (اختياري) — الدخول بالبريد أولًا مع بقاء اسم المستخدم يعمل.</summary>
    public string? Email { get; set; }

    /// <summary>اتركه فارغًا ليُنشأ الحساب بلا كلمة مرور حتى يضعها المالك من شاشة المستخدمين.</summary>
    public string Password { get; set; } = string.Empty;
    public Role Role { get; set; } = Role.BookingClerk;
    public string? Phone { get; set; }
    public int? OfficeId { get; set; }
}

public sealed class CreateBusRequest
{
    public string Number { get; set; } = string.Empty;
    public int SeatCapacity { get; set; } = 49;
    public string BusType { get; set; } = "عادية";
    public int? OfficeId { get; set; }
    public int? OdometerKm { get; set; }
    public int? KmLastMaintenance { get; set; }

    /// <summary>بيانات التتبع واللوحة ومركز التكلفة (طلب المالك ٢٤ ديسمبر: ربط تراب).</summary>
    public string? PlateNumber { get; set; }
    public string? CostCenter { get; set; }
    public string? TrackingProviderId { get; set; }
    public string? PetroappBusId { get; set; }

    /// <summary>الطراز وتاريخا الرخصة والتأمين ومزوّد التتبع (عيب ٢٧ ديسمبر: كانت تُهمَل عند الإنشاء).</summary>
    public string? Model { get; set; }
    public string? LicenceExpiry { get; set; }
    public string? InsuranceExpiry { get; set; }
    public string? TrackingProvider { get; set; }
}

public sealed class CreateDriverRequest
{
    public string FullName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? LicenseNumber { get; set; }
    public int? OfficeId { get; set; }
    public string? NationalId { get; set; }
    public string? HireDate { get; set; }
    public string? Address { get; set; }
    public decimal DefaultPay { get; set; }
    public bool? IsActive { get; set; }
    public string? LicenceExpiry { get; set; }
}

public sealed class CreateOfficeRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Address { get; set; }
}

public sealed class TreasurySummary
{
    public decimal TotalIn { get; init; }
    public decimal TotalOut { get; init; }
    public decimal Balance => TotalIn - TotalOut;
    public decimal TodayIn { get; init; }
    public decimal TodayOut { get; init; }
    public decimal TodayNet => TodayIn - TodayOut;
    public int Count { get; init; }
}

public sealed class MaintenanceRequest
{
    public int BusId { get; set; }
    public string? Date { get; set; }
    public string? Type { get; set; }
    public decimal Cost { get; set; }
    public int? OdometerKm { get; set; }
    public string? NextDate { get; set; }
    public int? NextKm { get; set; }
    public string? Note { get; set; }
}

public sealed class FuelRequest
{
    public int BusId { get; set; }
    public string? Date { get; set; }
    public decimal Litres { get; set; }
    public decimal Cost { get; set; }
    public int? OdometerKm { get; set; }
    public int? TripId { get; set; }
    public string? Note { get; set; }
}

public sealed class FleetDocumentRequest
{
    public string? OwnerType { get; set; }
    public int OwnerId { get; set; }
    public string? Kind { get; set; }
    public string? Number { get; set; }
    public string? ExpiresAt { get; set; }
    public string? Url { get; set; }
    public string? Note { get; set; }
}

public sealed class PackageRequest
{
    public string? Name { get; set; }
    public int Months { get; set; } = 1;
    public decimal Price { get; set; }
    public int Trips { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class SellSubscriptionRequest
{
    public string? CustomerName { get; set; }
    public string? Phone { get; set; }
    public int PackageId { get; set; }
    public string? StartDate { get; set; }
    public int Trips { get; set; }
    public decimal Price { get; set; }
    public string? PaymentMethod { get; set; }
    public string? Terms { get; set; }
}

public sealed class ShareLocationRequest
{
    public int TripId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? AccuracyMeters { get; set; }
}

public sealed class RemitRequest
{
    public int TripId { get; set; }

    /// <summary>الخزنة التي يدخلها المال (إلزامية، طلب المالك ٢٤ ديسمبر) — تُقيَّد عليها الحركة.</summary>
    public int CashOfficeId { get; set; }

    /// <summary>خزنة داخل المكتب (طلب المالك ٢٤ ديسمبر: خزائن متعددة). فارغة = خزنة المكتب.</summary>
    public int? CashBoxId { get; set; }
    public int UserId { get; set; }
    public decimal Amount { get; set; }
    public string? Method { get; set; }
    public string? Kind { get; set; }
    public string? Note { get; set; }

    /// <summary>مبالغ الاستلام لكل طريقة (طلب المالك ٢٤ ديسمبر): نقدي/محفظة/إنستاباي — المجموع هو المبلغ المستلم.</summary>
    public decimal Cash { get; set; }
    public decimal Wallet { get; set; }
    public decimal Insta { get; set; }
}

/// <summary>
/// سطر تعديل واحد في صفحة تعديل الحجز كاملًا (طلب المالك ٢٣ ديسمبر): كل مقاعد الحجز تُعدَّل في صفحة
/// واحدة وتُحفظ مرة واحدة، بدل تعديل تذكرة واحدة في كل مرة.
/// </summary>
public sealed class TicketEditRow
{
    public int TicketId { get; set; }
    public string? PassengerName { get; set; }
    public string? PassengerPhone { get; set; }
    public int? SeatNumber { get; set; }
    public int? BoardStationId { get; set; }
    public int? AlightStationId { get; set; }
    public string? BoardingTime { get; set; }
    public decimal? Price { get; set; }
    public decimal? PaidCash { get; set; }
    public decimal? PaidWallet { get; set; }
    public decimal? PaidInsta { get; set; }
    public decimal? PaidSub { get; set; }
    public string? Note { get; set; }
    public int? Bags { get; set; }
}

/// <summary>
/// البند ١٨ (أمر المالك ٢٦ ديسمبر): حجز الذهاب والعودة معًا في خطوة واحدة — مقعدان وسعران
/// في نفس الشاشة، وتذكرة لكل رحلة، والاثنتان في مجموعة واحدة فتُلغيان معًا إن لزم.
/// المدفوع والخصم يُوزَّعان على الرحلتين بنسبة سعر كل رحلة.
/// </summary>
public sealed class RoundTripRequest
{
    /// <summary>رحلة الذهاب ومقعدها.</summary>
    public BookSeatRequest Out { get; set; } = new();

    /// <summary>رحلة العودة ومقعدها — نفس الراكب ونفس طرق الدفع.</summary>
    public BookSeatRequest Return { get; set; } = new();
}
