namespace CodeBus.Core.Domain;

/// <summary>رحلة على خط سير محدد بتاريخ ووقت انطلاق وسعر تذكرة.</summary>
public class Trip
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string LineName { get; set; } = string.Empty;
    public string OriginCity { get; set; } = string.Empty;
    public string DestinationCity { get; set; } = string.Empty;

    /// <summary>مجموعة الرحلة (said/cairo) — تُشتق من مجموعة المكتب وتُحفظ مع الرحلة (أمر المالك ٢:٠٥).</summary>
    public string? Group { get; set; }

    public DateTime DepartureAtUtc { get; set; }
    public string BusNumber { get; set; } = string.Empty;

    /// <summary>أجر السائق المتفق عليه لهذه الرحلة (يُحفظ من شاشة الرحلة).</summary>
    public decimal DriverPay { get; set; }

    /// <summary>أجر أو بدل المشرف لهذه الرحلة.</summary>
    public decimal SupervisorPay { get; set; }

    /// <summary>مشرف الرحلة (اختياري).</summary>
    public int? SupervisorId { get; set; }

    /// <summary>اسم المشرف كما يُحفظ وقت الحفظ (لعرضه في الرحلة).</summary>
    public string? SupervisorName { get; set; }

    /// <summary>
    /// مقاعد العائلات/النساء (أمر المالك ٢٥ ديسمبر): خيار **مطفأ افتراضيًا** لا يعمل إلا بتفعيل المالك،
    /// ويحجز مقاعد محددة بأرقامها فلا تُباع إلا بتأشيرة «عائلة/سيدة» على التذكرة.
    /// </summary>
    public bool FamilySeatsEnabled { get; set; }
    /// <summary>أرقام المقاعد المحجوزة للعائلات/النساء، مفصولة بفواصل — تُملأ عند التفعيل فقط.</summary>
    public string? FamilySeats { get; set; }

    /// <summary>توزيع المقاعد بين المكاتب: JSON على شكل {"officeId":{"f":من,"t":إلى}}.</summary>
    public string? SeatAllocJson { get; set; }

    /// <summary>المكاتب المشتركة: JSON مصفوفة أرقام مكاتب يحق لموظفيها رؤية الرحلة والبيع على مقاعدها.</summary>
    public string? SharedOfficesJson { get; set; }
    /// <summary>موجات الصعود (قرار ٣١ ديسمبر): وقت صعود كل محطة — JSON {"stationId":"HH:mm"}.</summary>
    public string? BoardWavesJson { get; set; }

    /// <summary>المحطات الوسيطة بالترتيب: "اسم|HH:mm;..."</summary>
    public string? IntermediateStationsJson { get; set; }
    /// <summary>محطات الصعود المسموحة: "id,id,..."</summary>
    public string? BoardStationsJson { get; set; }
    /// <summary>محطات النزول المسموحة: "id,id,..."</summary>
    public string? AlightStationsJson { get; set; }
    public int SeatCapacity { get; set; }
    public decimal TicketPrice { get; set; }

    // ==== التكلفة الفعلية للرحلة الخارجية (طلب المالك ٢٦ ديسمبر) ====
    /// <summary>مسافة الرحلة بالكيلومترات.</summary>
    public decimal? ExtDistanceKm { get; set; }

    /// <summary>استهلاك الحافلة لترًا لكل ١٠٠ كم (فارغ = يُحسب من آخر تعبئتين إن أمكن).</summary>
    public decimal? ExtConsumptionL100 { get; set; }

    /// <summary>سعر لتر السولار المستخدم في الحساب (فارغ = آخر تعبئة).</summary>
    public decimal? ExtDieselPrice { get; set; }

    /// <summary>إكرامية السائق/الطاقم.</summary>
    public decimal? ExtTip { get; set; }

    /// <summary>كارتات (رسوم طرق/بوابات).</summary>
    public decimal? ExtCards { get; set; }
    // ==== المسافة الفعلية من جهاز التتبّع (فكرة المالك ٢٨ ديسمبر) ====
    /// <summary>مسافة الجهاز (GPS) لحظة الانطلاق بالكيلومتر — تُختم مرة واحدة عند أول انتقال إلى «انطلقت».</summary>
    public decimal? GpsStartKm { get; set; }
    /// <summary>المسافة الفعلية المقطوعة (GPS) عند الإغلاق = قراءة الإغلاق − قراءة الانطلاق.</summary>
    public decimal? GpsActualKm { get; set; }

    public TripStatus Status { get; set; } = TripStatus.Scheduled;
    public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    /// <summary>رحلة خارجية ذهاب وعودة (اختيار المالك ٢٧ ديسمبر) — false = ذهاب فقط.</summary>
    public bool ExtRoundTrip { get; set; }

    /// <summary>عمولة وكيل للرحلة الخارجية (تُضاف إلى التكلفة الفعلية).</summary>
    public decimal? ExtAgentCommission { get; set; }

    /// <summary>مصروفات أخرى للرحلة الخارجية (طلب المالك ٢٧ ديسمبر) — تُضاف إلى التكلفة الفعلية.</summary>
    public decimal? ExtOtherCost { get; set; }

    /// <summary>هامش الربح المستخدم في اقتراح سعر البيع (٪) — يُحفظ مع الرحلة فلا يتغير بأثر رجعي.</summary>
    public decimal? ExtMarginPercent { get; set; }

    /// <summary>سعر بيع الرحلة الخارجية كما يعتمده المالك (الرحلة كلها، لا مقعد).</summary>
    public decimal? ExtSalePrice { get; set; }

    // ===== الرحلة الخارجية بعقد مع جهة (طلب المالك ٢٧ ديسمبر) =====
    /// <summary>الجهة المتعاقدة: اسم العميل أو الوكيل.</summary>
    public string? ExtClientName { get; set; }
    /// <summary>تليفون الجهة المتعاقدة.</summary>
    public string? ExtClientPhone { get; set; }
    /// <summary>رقم العقد مع الجهة.</summary>
    public string? ExtContractNo { get; set; }
    /// <summary>العربون المدفوع مقدمًا من الجهة.</summary>
    public decimal? ExtDeposit { get; set; }
    /// <summary>عدد ليالي المبيت في الرحلة.</summary>
    public int? ExtStayNights { get; set; }
    /// <summary>بدل إقامة السائق (يدخل التكلفة الفعلية).</summary>
    public decimal? ExtDriverLodging { get; set; }
    /// <summary>بدل إقامة المشرف (يدخل التكلفة الفعلية).</summary>
    public decimal? ExtSupervisorLodging { get; set; }
    /// <summary>رسوم مواقف.</summary>
    public decimal? ExtParking { get; set; }
    /// <summary>رسوم بوابات.</summary>
    public decimal? ExtGates { get; set; }
    /// <summary>رسوم تصاريح.</summary>
    public decimal? ExtPermits { get; set; }
    /// <summary>وقت الإقلاع الفعلي.</summary>
    public DateTime? ExtDepartedActualUtc { get; set; }
    /// <summary>وقت العودة الفعلي.</summary>
    public DateTime? ExtReturnedActualUtc { get; set; }
    /// <summary>ساعات انتظار زائدة عن المتفق.</summary>
    public decimal? ExtWaitHours { get; set; }
    /// <summary>أجر ساعة الانتظار.</summary>
    public decimal? ExtWaitRate { get; set; }

    public int OfficeId { get; set; }
    public Office? Office { get; set; }
    public int? BusId { get; set; }
    public Bus? Bus { get; set; }
    public int? DriverId { get; set; }
    public Driver? Driver { get; set; }

    /// <summary>رحلة خارجية (خارج المحافظة/خط طويل) — تُعرض وتُفلتر على حدة.</summary>
    public bool IsExternal { get; set; }

    /// <summary>
    /// البند ٦٥: رحلة خاصة (charter) — مستقلة عن «خارجية» ويمكن أن تُجمع معها.
    /// مقاعدها ليست للبيع: لا تُعرض في الحجز العام. الفارغ = رحلة عادية كما هي اليوم.
    /// </summary>
    public bool IsCharter { get; set; }

    /// <summary>الجهة المستأجرة للرحلة الخاصة (اختياري) — نادٍ أو شركة أو مناسبة.</summary>
    public string? CharterEntity { get; set; }

    /// <summary>الحجز العام أونلاين مفتوح لهذه الرحلة (القديمة: bookable).</summary>
    public bool Bookable { get; set; }

    /// <summary>الجدول الأسبوعي الذي وُلّدت منه هذه الرحلة (null للرحلات اليدوية).</summary>
    public int? ScheduleId { get; set; }

    /// <summary>وقت الوصول المتوقع، ويُستخدم في منع تعارض الحافلة أو السائق.</summary>
    public DateTime ArrivalAtUtc { get; set; }

    /// <summary>وقت الانطلاق الفعلي (يُسجَّل لحظة تغيير الحالة إلى «انطلقت») — أساس مؤشر التزام السائق.</summary>
    public DateTime? DepartedAtUtc { get; set; }

    /// <summary>
    /// وقت الوصول الفعلي (أمر main ٢٨ ديسمبر): يسجّله المشرف أو المدير من صفحة الرحلة.
    /// لا يُقبل قبل وقت الإقلاع الفعلي، والتأخير يُحسب منه مقابل الوصول المقرر.
    /// </summary>
    public DateTime? ArrivedAtUtc { get; set; }
}
