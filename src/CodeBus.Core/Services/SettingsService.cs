using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// إعدادات البرنامج المخزّنة في قاعدة البيانات (اسم الشركة، الهاتف، نسبة الاسترداد، إيقاف البيع).
/// جدول مستقل يُنشأ عند الإقلاع إن لم يكن موجودًا، فلا يحتاج ترحيلًا ولا يمسّ البيانات القائمة.
/// </summary>
public sealed class SettingsService
{
    public const string CompanyName = "company.name";
    public const string CompanyPhone = "company.phone";

    /// <summary>رقم المحفظة التي يحوّل عليها العميل في صفحة الحجز (أمر المالك ٣١ ديسمبر).
    /// فارغ = يُستخدم رقم الشركة نفسه.</summary>
    public const string CompanyWallet = "company.wallet";

    /// <summary>رابط دفع إنستاباي (IPA) على مستوى الشركة (أمر المالك ٢:٣٣ ص) — يتقدّم عليه رابط المكتب إن وُجد.</summary>
    public const string CompanyInstaPayLink = "company.instapayLink";

    /// <summary>عنوان إنستاباي للشركة (مثل kodbus@instapay).</summary>
    public const string CompanyInstaPayAddress = "company.instapayAddress";

    /// <summary>صورة QR فودافون كاش للشركة (أمر المالك ٣:٥٧ ص) — يرفعها المالك مرة، تظهر في كل روابط الدفع.</summary>
    public const string VodafoneQrFile = "pay.vodafoneQrFile";
    public const string RefundPercent = "ticket.refundPercent";
    public const string SalesHold = "sales.hold";

    /// <summary>أمر main ١ يناير: من أوقف البيع ومتى — وملخّص آخر تعليق ومدته بالدقائق.</summary>
    public const string SalesHoldBy = "sales.hold.by";
    public const string SalesHoldSince = "sales.hold.since";
    public const string SalesHoldLastBy = "sales.hold.last.by";
    public const string SalesHoldLastMinutes = "sales.hold.last.minutes";
    public const string SalesHoldLastEnded = "sales.hold.last.ended";
    public const string PrinterName = "printer.ticket";
    public const string PrintOffsetMm = "printer.offsetMm";

    /// <summary>مدة تثبيت الحجز الهاتفي بالدقائق (القديمة: holdMin، الافتراضي 15).</summary>
    public const string HoldMinutes = "booking.holdMinutes";

    /// <summary>آخر ساعة يُسمح فيها بالبيع على رحلة (بتوقيت القاهرة، من اليوم التالي للانطلاق) — أمر المالك ٣١ ديسمبر، الافتراضي ٥ ص.</summary>
    public const string SaleCutoffHour = "sales.cutoffHour";

    /// <summary>مقاس ورق طابعة التذاكر: 58 / 80 / a4 (القديمة: paperSize).</summary>
    public const string PaperSize = "printer.paperSize";

    /// <summary>شكل التذكرة المطبوعة: design أو plain (القديمة: ticketDesign).</summary>
    public const string TicketDesign = "printer.ticketDesign";

    /// <summary>طباعة سطر «بواسطة» على التذكرة (القديمة: printBy، الافتراضي نعم).</summary>
    public const string PrintBy = "printer.printBy";

    /// <summary>إشعار الحجز الأولين (القديمة: notifyFirstTwo) — يُحفظ ويُقرأ من نفس الجدول.</summary>
    public const string NotifyFirstTwo = "booking.notifyFirstTwo";

    // إعداد المحاسبة (الشاشة القديمة accset)
    public const string AccountingAutoPost = "accounts.autoPost";

    /// <summary>
    /// أمر المالك ٣٠ ديسمبر: «إظهار القيود التجريبية في التقارير» — مطفأ افتراضيًا.
    /// القيد التجريبي يبقى في الدفتر ولا يُحذف؛ المفتاح يخفيه من القوائم والتقارير فقط، وبيد المالك.
    /// </summary>
    public const string ShowTestEntries = "accounts.showTestEntries";
    public const string MapCash = "accounts.map.cash";
    public const string MapAr = "accounts.map.ar";
    public const string MapRevenue = "accounts.map.rev";
    public const string MapRefund = "accounts.map.refund";
    public const string MapVat = "accounts.map.vat";
    public static string MapOfficeCash(int officeId) => $"accounts.map.office.{officeId}";

    // إعدادات الصيانة والتنبيهات (القديمة: settings.kmAlert / kmPerLiter / docAlertDays / mtypes)
    /// <summary>أيام العمل المتوقعة في الشهر لحساب الغياب في جدول المرتبات (البند: جدول المرتبات).</summary>
    public const string PayrollWorkDays = "payroll.workDaysPerMonth";

    /// <summary>قوالب رسائل واتساب لكل مستند (البند ٣٥) — الخانات تُملأ تلقائيًا عند الإرسال.</summary>
    public const string MsgTemplateTicket = "msg.template.ticket";
    public const string MsgTemplateTrip = "msg.template.trip";
    public const string MsgTemplateInvoice = "msg.template.invoice";

    public const string DefaultTicketTemplate =
        "أهلًا {الاسم}،\nتذكرة رحلتك {الرحلة} يوم {التاريخ} الساعة {الوقت} — المقعد {المقعد}.\nكود باص — للاستفسار: {هاتف الشركة}";
    public const string DefaultTripTemplate =
        "أهلًا {الاسم}،\nرحلتك {الرحلة} يوم {التاريخ} الساعة {الوقت} من {من} إلى {إلى}.\nكود باص — للاستفسار: {هاتف الشركة}";
    public const string DefaultInvoiceTemplate =
        "أهلًا {الاسم}،\nفاتورتك {الفاتورة} بمبلغ {المبلغ} ج.م.\nكود باص — للاستفسار: {هاتف الشركة}";

    public const string FleetKmAlert = "fleet.kmAlert";
    public const string FleetKmPerLitre = "fleet.kmPerLitre";
    public const string FleetDocAlertDays = "fleet.docAlertDays";
    public const string FleetMaintTypes = "fleet.maintTypes";

    /// <summary>أنواع الأعطال في تذاكر الصيانة (البند ١٦).</summary>
    public const string FleetFaultTypes = "fleet.faultTypes";

    /// <summary>الفنيون وأوقاتهم/هواتفهم في تذاكر الصيانة (البند ١٦).</summary>
    public const string FleetTechnicians = "fleet.technicians";

    /// <summary>نوع الموظف وعمولته (القديمة: settings.agents[email] = {kind,amt}).</summary>
    public static string AgentKey(string email) => "users.agent." + (email ?? string.Empty).ToLowerInvariant();

    /// <summary>نص «رسالة اطمئنان للركاب» بعد انتهاء الرحلة (قابل للتعديل من الإعدادات).</summary>
    /// <summary>رصيد أول المدة للخزينة (القديمة: settings.cashOpen) — مفتاح لكل مكتب.</summary>
    public const string CashOpening = "cash.opening";

    /// <summary>شهر بداية السنة المالية (١ = يناير) — تقارير «بالسنة» تتبعه، كما في إعداد المحاسبة.</summary>
    public const string FiscalStartMonth = "accounting.fiscalStartMonth";

    /// <summary>نسبة تأمينات الموظف % (القديمة: payCfg().ins + «حفظ النسب»).</summary>
    public const string PayrollInsurancePercent = "payroll.insurancePercent";

    /// <summary>نسبة تأمينات تتحمّلها الشركة % (أمر المالك ٢٤ ديسمبر: نسبة من الموظف ونسبة من الشركة).</summary>
    public const string PayrollInsuranceCompanyPercent = "payroll.insuranceCompanyPercent";
    // ===== البند ٤٩: قواعد الجزاءات =====
    /// <summary>دقائق سماح في الشهر قبل احتساب خصم التأخير (٠ = بلا سماح).</summary>
    public const string HrLateGraceMinutes = "hr.lateGraceMinutes";
    /// <summary>معامل خصم يوم الغياب (١ = يوم كامل، ٠٫٥ = نصف يوم).</summary>
    public const string HrAbsenceDayFactor = "hr.absenceDayFactor";
    /// <summary>سقف إجمالي الخصم ٪ من الأساسي (٠ = بلا سقف).</summary>
    public const string HrDeductionCapPercent = "hr.deductionCapPercent";
    /// <summary>عدد خطوات اعتماد الإجازة: ١ (المالك مباشرة) أو ٢ (مدير ثم مالك).</summary>
    public const string HrLeaveApprovalSteps = "hr.leaveApprovalSteps";
    /// <summary>نسبة عمولة البيع على مبيعات الموظف في الشهر (٠ = بلا عمولة).</summary>
    public const string HrSalesCommissionPercent = "hr.salesCommissionPercent";

    public const string WellbeingMessage = "trip.wellbeingMessage";

    /// <summary>أمر المالك ٣٠ ديسمبر: نص رسالة المديرين (رصيد بتروآب) — قابل للتحرير من الشاشة.</summary>
    public const string ManagersMessage = "users.managersMessage";

    /// <summary>النص الافتراضي لرسالة المديرين.</summary>
    public const string DefaultManagersMessage =
        "كود باص — تنبيه رصيد بتروآب\nالرصيد الحالي: … جنيه\nمطلوب مراجعة الرصيد وشحنه قبل الرحلة القادمة.";

    /// <summary>النص الافتراضي — يُستبدل بصيغة المالك المعتمدة حين تصل.</summary>
    public const string DefaultWellbeingMessage = "كود باص — نتمنى أن تكون رحلتك معنا كانت مريحة يا {الاسم}. لو احتجت أي شيء أو عندك ملاحظة على الرحلة، كلّمنا على نفس الرقم. شكرًا لثقتك بنا.";

    public const string DefaultCompanyName = "كود باص";
    public const string DefaultCompanyPhone = "01222201278";
    // ===== البند ٣٤: إعدادات البيع =====
    /// <summary>هل الخصم مسموح على سطور الفاتورة؟ الافتراضي: مسموح (سلوك اليوم).</summary>
    public const string SalesDiscountAllowed = "sales.discountAllowed";
    /// <summary>الحد الأقصى للخصم ٪ على سطر الفاتورة. فراغ = بلا حد (سلوك اليوم).</summary>
    public const string SalesMaxDiscountPercent = "sales.maxDiscountPercent";

    /// <summary>سقف صرف الخزينة: صرف بهذا المبلغ أو أكثر يصير طلب صرف ينتظر اعتماد المدير. صفر = بلا سقف.</summary>
    public const string TreasuryApprovalThreshold = "treasury.approvalThreshold";

    /// <summary>مدة الوردية بالساعات (أمر المالك ٢٨ ديسمبر) — بها يُحسب «كم بقي من وقت الوردية». فارغ = غير محدد، ولا يُخترع رقم.</summary>
    public const string ShiftHours = "shift.hours";
    /// <summary>منع البيع بأقل من التكلفة — يُحفظ الآن ويُطبَّق عند وجود تكلفة للأصناف (بنود المخزون ٤٠–٤٦).</summary>
    public const string SalesBlockBelowCost = "sales.blockBelowCost";
    /// <summary>ما يظهر في الفاتورة: الرقم الضريبي للشركة / الهاتف / الملاحظة / رمز QR. الافتراضي مطابق لليوم.</summary>
    public const string InvoiceShowTaxNumber = "invoice.showTaxNumber";
    public const string InvoiceShowPhone = "invoice.showPhone";
    public const string InvoiceShowNote = "invoice.showNote";
    public const string CompanyTaxNumber = "company.taxNumber";

    private readonly Data.CodeBusDbContext _db;

    /// <summary>
    /// الحد الأدنى لفرق يُغلق البيع تلقائيًا على المكتب (قرار main ٣١ ديسمبر): الافتراضي ٥ ج.م،
    /// وقابل للتعديل من إعدادات البيع ويمكن جعله صفرًا. الفرق الأقل يُسجَّل «فرق صغير» ولا يُغلق شيئًا.
    /// </summary>
    public const string ReadOnlyMinDiff = "readonly.minDiff";
    public const decimal DefaultReadOnlyMinDiff = 5m;

    public SettingsService(Data.CodeBusDbContext db) => _db = db;

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE IF NOT EXISTS AppSettings (\"Key\" TEXT NOT NULL PRIMARY KEY, \"Value\" TEXT NOT NULL);", ct);

    public async Task<Dictionary<string, string>> AllAsync(CancellationToken ct = default)
    {
        // كاش ١٠ ثوانٍ: كل صفحة تقرأ الإعدادات عشرات المرات، وكان كل قراءة استعلامًا مستقلًا.
        var scope = Data.StaticCache.Scope(_db.Database.GetConnectionString());
        if (Data.StaticCache.TrySettings(scope, out var cached)) return cached;
        await EnsureTableAsync(ct);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT \"Key\", \"Value\" FROM AppSettings";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(0)) result[reader.GetString(0)] = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
        }
        Data.StaticCache.PutSettings(scope, result);
        return result;
    }

    public async Task<string> GetAsync(string key, string fallback, CancellationToken ct = default)
    {
        var all = await AllAsync(ct);
        return all.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        // SQLite يستخدم ON CONFLICT، وSQL Server لا يعرفها: تحديث ثم إدراج إن لم يوجد.
        cmd.CommandText = _db.Database.IsSqlServer()
            ? "UPDATE AppSettings SET [Value] = @v WHERE [Key] = @k; IF @@ROWCOUNT = 0 INSERT INTO AppSettings ([Key], [Value]) VALUES (@k, @v);"
            : "INSERT INTO AppSettings (\"Key\", \"Value\") VALUES (@k, @v) ON CONFLICT(\"Key\") DO UPDATE SET \"Value\" = @v";
        var pk = cmd.CreateParameter(); pk.ParameterName = "@k"; pk.Value = key; cmd.Parameters.Add(pk);
        var pv = cmd.CreateParameter(); pv.ParameterName = "@v"; pv.Value = value ?? string.Empty; cmd.Parameters.Add(pv);
        await cmd.ExecuteNonQueryAsync(ct);
        Data.StaticCache.InvalidateSettings(Data.StaticCache.Scope(_db.Database.GetConnectionString()));
    }

    /// <summary>حذف مفتاح إعداد نهائيًا — لمسح الأسرار المنتهية (رمز جلسة بتروآب بعد 401 مثلًا).</summary>
    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = _db.Database.IsSqlServer()
            ? "DELETE FROM AppSettings WHERE [Key] = @k;"
            : "DELETE FROM AppSettings WHERE \"Key\" = @k;";
        var pk = cmd.CreateParameter(); pk.ParameterName = "@k"; pk.Value = key; cmd.Parameters.Add(pk);
        await cmd.ExecuteNonQueryAsync(ct);
        Data.StaticCache.InvalidateSettings(Data.StaticCache.Scope(_db.Database.GetConnectionString()));
    }

    public async Task<bool> IsSalesHoldAsync(CancellationToken ct = default)
        => (await GetAsync(SalesHold, "0", ct)) == "1";

    public async Task<(string Company, string Phone)> BrandAsync(CancellationToken ct = default)
        => (await GetAsync(CompanyName, DefaultCompanyName, ct), await GetAsync(CompanyPhone, DefaultCompanyPhone, ct));
}
