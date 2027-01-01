using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Data;

public class CodeBusDbContext : DbContext
{
    public CodeBusDbContext(DbContextOptions<CodeBusDbContext> options) : base(options) { }

    /// <summary>بصمة تغيير عامة: تزيد عند كل كتابة ناجحة، فتُعلم كل الشاشات المفتوحة أن البيانات تغيّرت (طلب المالك: نفس الثانية).</summary>
    public static long Revision => System.Threading.Interlocked.Read(ref _revision);
    private static long _revision;
    /// <summary>خطّاف يُنادى فور أي كتابة ناجحة (تضبطه طبقة الويب لتبثّ التغيير للمتصفحات في الحال).</summary>
    public static Action<long>? OnWritten;
    public static void BumpRevision()
    {
        var rev = System.Threading.Interlocked.Increment(ref _revision);
        try { OnWritten?.Invoke(rev); } catch { }
    }

    /// <summary>حارس يمنع تكرار الترحيل التلقائي داخل نفس الحفظة (قيد اليومية يُحفظ بنفس السياق).</summary>
    private bool _autoPosting;
    private static readonly Services.IAppClock PostingClock = new Services.SystemClock();

    /// <summary>ختم القيود الجديدة بالشركة الأساسية (البند ١٠): شركة واحدة الآن، والبنية تسمح بالإضافة.</summary>
    private void StampCompany()
    {
        var added = ChangeTracker.Entries<JournalEntry>().Where(e => e.State == EntityState.Added && e.Entity.CompanyId == 0).ToList();
        if (added.Count == 0) return;
        int baseId;
        try
        {
            baseId = Companies.AsNoTracking().Where(c => c.IsBase).Select(c => c.Id).FirstOrDefault();
        }
        catch { baseId = 0; }
        if (baseId == 0) baseId = 1;
        foreach (var e in added) e.Entity.CompanyId = baseId;
    }

    /// <summary>
    /// قفل قاعدة البيانات (أمر المالك ٢٩ ديسمبر): لا حذف لمستندات المال والتشغيل من أي شاشة.
    /// يُفتح فقط لمسارين بأمر صاحب البيانات نفسه: تصفير رحلات ملغاة، وحذف بوليصة «بلا أثر» —
    /// وكلاهما يكتب سطر تدقيق. أي حذف آخر يُرفض برسالة عربية واضحة قبل وصوله لقاعدة البيانات.
    /// </summary>
    public bool AllowHardDelete { get; set; }

    private static readonly Type[] ProtectedForDelete =
    {
        typeof(Domain.Ticket), typeof(Domain.Trip), typeof(Domain.TreasuryTransaction),
        typeof(Domain.JournalEntry), typeof(Domain.JournalLine), typeof(Domain.AppUser),
        typeof(Domain.Office), typeof(Domain.Bus), typeof(Domain.Driver), typeof(Domain.Shipment)
    };

    /// <summary>
    /// استثناء محدود بالمعرّف (أمر المالك ٣١ ديسمبر): يُسمح بالحذف النهائي لمكتب بعينه وحساباته فقط،
    /// ثم يُفرَّغ فورًا بعد الحفظ. القاعدة العامة باقية لكل ما عدا ذلك.
    /// </summary>
    public HashSet<int> AllowHardDeleteOfficeIds { get; } = new();

    private void BlockHardDeletes()
    {
        if (AllowHardDelete) return;
        var bad = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Deleted && ProtectedForDelete.Contains(e.Entity.GetType()))
            .Where(e => !(e.Entity is Office o && AllowHardDeleteOfficeIds.Contains(o.Id)))
            .Where(e => !(e.Entity is AppUser u && u.OfficeId is int uo && AllowHardDeleteOfficeIds.Contains(uo)))
            .Select(e => e.Entity.GetType().Name)
            .Distinct().ToList();
        if (bad.Count == 0) return;
        throw new InvalidOperationException(
            "قاعدة المالك: لا حذف لمستندات المال والتشغيل (" + string.Join(" · ", bad) +
            "). استخدم الإبطال أو القيد العكسي، أو ألغِ العملية.");
    }

    public override int SaveChanges()
    {
        BlockHardDeletes();
        StampCompany();
        var pending = PendingTreasuryMovements();
        var n = base.SaveChanges();
        if (n > 0) BumpRevision();
        if (!_autoPosting && pending.Count > 0)
        {
            _autoPosting = true;
            try { Services.TreasuryPostingService.PostNewAsync(this, pending, PostingClock).GetAwaiter().GetResult(); }
            finally { _autoPosting = false; }
        }
        return n;
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        BlockHardDeletes();
        StampCompany();
        var pending = PendingTreasuryMovements();
        var n = await base.SaveChangesAsync(cancellationToken);
        if (n > 0) BumpRevision();
        // قاعدة المالك ٢٤ ديسمبر: كل مستند يرحّل قيده بنفسه وفي نفس المعاملة، لا ترحيل باليد.
        if (!_autoPosting && pending.Count > 0)
        {
            _autoPosting = true;
            try { await Services.TreasuryPostingService.PostNewAsync(this, pending, PostingClock, cancellationToken); }
            finally { _autoPosting = false; }
        }
        return n;
    }

    /// <summary>حركات الخزينة المضافة في هذه الحفظة قبل تنفيذها (لتُرحَّل بعد الحفظ مباشرة).</summary>
    private List<TreasuryTransaction> PendingTreasuryMovements()
        => ChangeTracker.Entries<TreasuryTransaction>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .ToList();

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<LoginAudit> LoginAudits => Set<LoginAudit>();
    public DbSet<UserPresence> UserPresences => Set<UserPresence>();
    public DbSet<OwnerNotification> OwnerNotifications => Set<OwnerNotification>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<OnlineBooking> OnlineBookings => Set<OnlineBooking>();
    public DbSet<SeatAllocation> SeatAllocations => Set<SeatAllocation>();
    public DbSet<TreasuryTransaction> TreasuryTransactions => Set<TreasuryTransaction>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Office> Offices => Set<Office>();
    public DbSet<CashBox> CashBoxes => Set<CashBox>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<PaymentMethodSetting> PaymentMethods => Set<PaymentMethodSetting>();
    public DbSet<CustomerCategory> CustomerCategories => Set<CustomerCategory>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<Bus> Buses => Set<Bus>();
    public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<LetterOfGuarantee> LettersOfGuarantee => Set<LetterOfGuarantee>();
    public DbSet<TaxType> TaxTypes => Set<TaxType>();
    public DbSet<Driver> Drivers => Set<Driver>();
    public DbSet<BusMaintenance> BusMaintenances => Set<BusMaintenance>();
    public DbSet<FuelLog> FuelLogs => Set<FuelLog>();
    public DbSet<TrackingPosition> TrackingPositions => Set<TrackingPosition>();
    public DbSet<FleetDocument> FleetDocuments => Set<FleetDocument>();
    public DbSet<SubscriptionPackage> SubscriptionPackages => Set<SubscriptionPackage>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<TripLocation> TripLocations => Set<TripLocation>();
    public DbSet<EmployeeRemittance> EmployeeRemittances => Set<EmployeeRemittance>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<EmployeeCollection> EmployeeCollections => Set<EmployeeCollection>();
    public DbSet<CancellationRequest> CancellationRequests => Set<CancellationRequest>();
    public DbSet<ReconSettlement> ReconSettlements => Set<ReconSettlement>();
    public DbSet<SeatDelegation> SeatDelegations => Set<SeatDelegation>();
    public DbSet<TripReview> TripReviews => Set<TripReview>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<ApprovalStep> ApprovalSteps => Set<ApprovalStep>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<PayrollItem> PayrollItems => Set<PayrollItem>();
    public DbSet<EmployeeAdvance> EmployeeAdvances => Set<EmployeeAdvance>();
    public DbSet<Supervisor> Supervisors => Set<Supervisor>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Station> Stations => Set<Station>();
    public DbSet<LineTemplate> LineTemplates => Set<LineTemplate>();
    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<AppNotification> Notifications => Set<AppNotification>();
    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();
    public DbSet<TripSchedule> TripSchedules => Set<TripSchedule>();
    public DbSet<Route> Routes => Set<Route>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<SupplierPayment> SupplierPayments => Set<SupplierPayment>();
    public DbSet<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<SupplierNote> SupplierNotes => Set<SupplierNote>();
    public DbSet<ItemRef> ItemRefs => Set<ItemRef>();
    public DbSet<ShiftPlan> ShiftPlans => Set<ShiftPlan>();
    public DbSet<EmployeeLeave> EmployeeLeaves => Set<EmployeeLeave>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<EmployeeDocument> EmployeeDocuments => Set<EmployeeDocument>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<FingerprintDevice> FingerprintDevices => Set<FingerprintDevice>();
    public DbSet<EndOfService> EndOfServices => Set<EndOfService>();
    public DbSet<EmployeeBonus> EmployeeBonuses => Set<EmployeeBonus>();
    public DbSet<BookingAgent> BookingAgents => Set<BookingAgent>();
    public DbSet<AgentSettlement> AgentSettlements => Set<AgentSettlement>();
    public DbSet<Part> Parts => Set<Part>();

    /// <summary>الدفعة هـ: أسعار القطعة عند أكثر من مورد.</summary>
    public DbSet<PartSupplierPrice> PartSupplierPrices => Set<PartSupplierPrice>();

    /// <summary>تعبئات بتروآب (فواتير الوقود كما وصلت) وسجل دفعات الاستيراد.</summary>
    public DbSet<PetroAppFill> PetroAppFills => Set<PetroAppFill>();
    public DbSet<PetroAppBatch> PetroAppBatches => Set<PetroAppBatch>();
    public DbSet<PetroAppState> PetroAppStates => Set<PetroAppState>();
    public DbSet<PartMove> PartMoves => Set<PartMove>();
    public DbSet<CodeBus.Core.Domain.PartSerial> PartSerials => Set<CodeBus.Core.Domain.PartSerial>();
    public DbSet<CodeBus.Core.Domain.Coupon> Coupons => Set<CodeBus.Core.Domain.Coupon>();
    public DbSet<CodeBus.Core.Domain.Season> Seasons => Set<CodeBus.Core.Domain.Season>();
    public DbSet<CodeBus.Core.Domain.DiscountApproval> DiscountApprovals => Set<CodeBus.Core.Domain.DiscountApproval>();
    public DbSet<MaintenanceTicket> MaintenanceTickets => Set<MaintenanceTicket>();
    public DbSet<MaintenanceTicketPart> MaintenanceTicketParts => Set<MaintenanceTicketPart>();
    public DbSet<MaintenanceCostDoc> MaintenanceCostDocs => Set<MaintenanceCostDoc>();
    public DbSet<FleetRenewalRequest> FleetRenewalRequests => Set<FleetRenewalRequest>();
    public DbSet<FleetInsurancePolicy> FleetInsurancePolicies => Set<FleetInsurancePolicy>();
    public DbSet<FleetAccident> FleetAccidents => Set<FleetAccident>();
    public DbSet<Cheque> Cheques => Set<Cheque>();
    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();
    public DbSet<SalesInvoiceLine> SalesInvoiceLines => Set<SalesInvoiceLine>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<QuoteLine> QuoteLines => Set<QuoteLine>();
    public DbSet<CreditNote> CreditNotes => Set<CreditNote>();
    public DbSet<CustomerFollowUp> CustomerFollowUps => Set<CustomerFollowUp>();
    public DbSet<FleetInsuranceInstallment> FleetInsuranceInstallments => Set<FleetInsuranceInstallment>();
    public DbSet<Shipment> Shipments => Set<Shipment>();

    /// <summary>البند ٧٩: نقاط استلام وتسليم الشحن في المدن.</summary>
    public DbSet<ShippingPoint> ShippingPoints => Set<ShippingPoint>();

    /// <summary>البند ٨٠: روابط دفع الحجز التليفوني.</summary>
    public DbSet<PaymentLink> PaymentLinks => Set<PaymentLink>();

    /// <summary>تاريخ حالات الشحنات (البند ١٢).</summary>
    public DbSet<ShipmentStatusLog> ShipmentStatusLogs => Set<ShipmentStatusLog>();

    /// <summary>محفظة الوكيل (البند ١٥).</summary>
    public DbSet<AgentWalletEntry> AgentWalletEntries => Set<AgentWalletEntry>();
    public DbSet<Account> Accounts => Set<Account>();

    /// <summary>
    /// نطاق المكاتب المسموحة للمستخدم الحالي — يُملأ مرة واحدة في الطلب من Middleware.
    /// **null = لا تقييد** (سلوك اليوم). قائمة = لا تظهر إلا سطور هذه المكاتب في الأسطح المحمية.
    /// </summary>
    public int[]? ScopeOfficeIds { get; set; }

    protected override void OnModelCreating(ModelBuilder b)
    {
        // حارس واحد للمكاتب (لا في كل شاشة): فلتر عام على الأسطح الخمسة.
        // الافتراضي null ⇒ لا تقييد إطلاقًا، فلا يتغيّر سلوك أي مستخدم بلا إعداد صريح.
        b.Entity<Trip>().HasQueryFilter(e => ScopeOfficeIds == null || ScopeOfficeIds.Contains(e.OfficeId));
        b.Entity<Ticket>().HasQueryFilter(e => ScopeOfficeIds == null || ScopeOfficeIds.Contains(e.OfficeId));
        b.Entity<TreasuryTransaction>().HasQueryFilter(e => ScopeOfficeIds == null || (e.OfficeId != null && ScopeOfficeIds.Contains(e.OfficeId.Value)));
        b.Entity<Shipment>().HasQueryFilter(e => ScopeOfficeIds == null || (e.OfficeId != null && ScopeOfficeIds.Contains(e.OfficeId.Value)));
        b.Entity<Part>().HasQueryFilter(e => ScopeOfficeIds == null || (e.OfficeId != null && ScopeOfficeIds.Contains(e.OfficeId.Value)));

        // سطور تذكرة الصيانة: المفتاح الأجنبي TicketId (لا عمود ظل MaintenanceTicketId).
        b.Entity<MaintenanceTicket>(e =>
        {
            e.HasMany(t => t.Parts).WithOne().HasForeignKey(p => p.TicketId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<MaintenanceTicketPart>(e => e.HasIndex(p => p.TicketId));
        // أقساط التأمين: المفتاح الأجنبي PolicyId (لا عمود ظل FleetInsurancePolicyId).
        b.Entity<FleetInsurancePolicy>(e =>
        {
            e.HasMany(p => p.Installments).WithOne().HasForeignKey(i => i.PolicyId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<FleetInsuranceInstallment>(e => e.HasIndex(i => i.PolicyId));
        // فاتورة البيع الضريبية: المفتاح الأجنبي InvoiceId صريحًا (وإلا افترض EF عمود ظل).
        b.Entity<SalesInvoice>(e =>
        {
            e.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<SalesInvoiceLine>(e => e.HasIndex(l => l.InvoiceId));
        b.Entity<Quote>(e =>
        {
            e.HasMany(q => q.Lines).WithOne().HasForeignKey(l => l.QuoteId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<QuoteLine>(e => e.HasIndex(l => l.QuoteId));

        b.Entity<AppUser>(e =>
        {
            e.ToTable("Users");
            e.Property(x => x.UserName).HasMaxLength(64).IsRequired();
            e.Property(x => x.FullName).HasMaxLength(128).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(256).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(32);
            e.HasIndex(x => x.UserName).IsUnique();
        });

        b.Entity<Trip>(e =>
        {
            e.ToTable("Trips");
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.LineName).HasMaxLength(128).IsRequired();
            e.Property(x => x.OriginCity).HasMaxLength(64).IsRequired();
            e.Property(x => x.DestinationCity).HasMaxLength(64).IsRequired();
            e.Property(x => x.BusNumber).HasMaxLength(32).IsRequired();
            e.Property(x => x.TicketPrice).HasPrecision(18, 2);
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.DepartureAtUtc);
            e.HasIndex(x => x.OfficeId);
            e.HasIndex(x => new { x.BusId, x.DepartureAtUtc });
            e.HasIndex(x => new { x.DriverId, x.DepartureAtUtc });
            e.HasOne(x => x.Office).WithMany().HasForeignKey(x => x.OfficeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Bus).WithMany().HasForeignKey(x => x.BusId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Driver).WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Office>(e =>
        {
            e.ToTable("Offices");
            e.Property(x => x.Code).HasMaxLength(16).IsRequired();
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.Address).HasMaxLength(256);
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<Bus>(e =>
        {
            e.ToTable("Buses");
            e.Property(x => x.Number).HasMaxLength(32).IsRequired();
            e.Property(x => x.BusType).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => x.OfficeId);
        });

        b.Entity<Driver>(e =>
        {
            e.ToTable("Drivers");
            e.Property(x => x.FullName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(32).IsRequired();
            e.Property(x => x.LicenseNumber).HasMaxLength(64);
            e.HasIndex(x => x.OfficeId);
        });

        b.Entity<Ticket>(e =>
        {
            e.ToTable("Tickets");
            e.Property(x => x.TicketNumber).HasMaxLength(40).IsRequired();
            e.Property(x => x.PassengerName).HasMaxLength(128).IsRequired();
            e.Property(x => x.PassengerPhone).HasMaxLength(32);
            e.Property(x => x.Price).HasPrecision(18, 2);
            e.Property(x => x.CancelReason).HasMaxLength(256);
            e.HasIndex(x => x.TicketNumber).IsUnique();
            e.HasIndex(x => x.OfficeId);
            e.HasIndex(x => new { x.TripId, x.SeatNumber });
            e.HasOne(x => x.Trip).WithMany().HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Restrict);
        });

        // القيد الحاسم: لا يمكن أن يوجد كرسيان بنفس الرقم في نفس الرحلة، ولو في نفس اللحظة.
        b.Entity<SeatAllocation>(e =>
        {
            e.ToTable("SeatAllocations");
            // أجزاء الخط (أمر المالك ٣٠ ديسمبر): القيد على (الرحلة، الكرسي، الجزء) لا على الكرسي وحده،
            // فيجوز بيع الكرسي لجزئين لا يتقاطعان، ويبقى القيد مانعًا للبيع المزدوج على الجزء نفسه.
            e.HasIndex(x => new { x.TripId, x.SeatNumber, x.FromStationId, x.ToStationId }).IsUnique();
            e.HasIndex(x => x.TicketId).IsUnique();
        });

        b.Entity<TreasuryTransaction>(e =>
        {
            e.ToTable("TreasuryTransactions");
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Category).HasMaxLength(64).IsRequired();
            e.Property(x => x.Description).HasMaxLength(256).IsRequired();
            e.Property(x => x.ReferenceNumber).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.OccurredAtUtc);
            e.HasIndex(x => x.OfficeId);
        });

        b.Entity<Employee>(e =>
        {
            e.ToTable("Employees");
            e.Property(x => x.FullName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Job).HasMaxLength(64).IsRequired();
            e.Property(x => x.Salary).HasPrecision(18, 2);
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.NationalId).HasMaxLength(32);
            e.Property(x => x.Pin).HasMaxLength(12);
            e.Property(x => x.ExternalId).HasMaxLength(40);
            e.HasIndex(x => x.OfficeId);
            e.HasIndex(x => x.ExternalId);
        });

        b.Entity<EmployeeCollection>(e =>
        {
            e.ToTable("EmployeeCollections");
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Method).HasMaxLength(32).IsRequired();
            e.Property(x => x.Note).HasMaxLength(256);
            e.Property(x => x.ReferenceNumber).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.OccurredAtUtc);
            e.HasIndex(x => x.EmployeeId);
            e.HasIndex(x => x.OfficeId);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CancellationRequest>(e =>
        {
            e.ToTable("CancellationRequests");
            e.Property(x => x.TicketNumber).HasMaxLength(40);
            e.Property(x => x.Reference).HasMaxLength(64);
            e.Property(x => x.PayoutMethod).HasMaxLength(16);
        });

        b.Entity<ApprovalRequest>(e =>
        {
            e.ToTable("ApprovalRequests");
            e.Property(x => x.Title).HasMaxLength(256).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(64);
            e.HasMany(x => x.Steps).WithOne().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ApprovalStep>(e =>
        {
            e.ToTable("ApprovalSteps");
            e.Property(x => x.ApproverName).HasMaxLength(128);
        });

        b.Entity<JournalEntry>(e =>
        {
            e.ToTable("JournalEntries");
            e.Property(x => x.EntryDate).HasMaxLength(10).IsRequired();
            e.Property(x => x.Memo).HasMaxLength(512).IsRequired();
            e.Property(x => x.SourceType).HasMaxLength(32).IsRequired();
            e.Property(x => x.SourceId).HasMaxLength(64);
            e.Property(x => x.CreatedBy).HasMaxLength(64).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.EntryDate);
            e.HasIndex(x => x.OfficeId);
        });

        b.Entity<JournalLine>(e =>
        {
            e.ToTable("JournalLines");
            e.Property(x => x.AccountCode).HasMaxLength(16).IsRequired();
            e.Property(x => x.Debit).HasPrecision(18, 2);
            e.Property(x => x.Credit).HasPrecision(18, 2);
            e.Property(x => x.Memo).HasMaxLength(256).IsRequired();
            e.HasIndex(x => x.JournalEntryId);
            e.HasIndex(x => x.AccountCode);
        });

        b.Entity<AttendanceRecord>(e =>
        {
            e.ToTable("Attendance");
            e.Property(x => x.Date).HasMaxLength(10).IsRequired();
            e.Property(x => x.Source).HasMaxLength(16).IsRequired();
            e.Property(x => x.Note).HasMaxLength(256);
            e.Property(x => x.VoidReason).HasMaxLength(256);
            e.Property(x => x.Deduction).HasPrecision(18, 2);
            e.HasIndex(x => new { x.EmployeeId, x.Date });
            e.HasIndex(x => x.OfficeId);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<PayrollRun>(e =>
        {
            e.ToTable("PayrollRuns");
            e.Property(x => x.Period).HasMaxLength(7).IsRequired();
            e.Property(x => x.Status).HasMaxLength(16).IsRequired();
            e.Property(x => x.CreatedBy).HasMaxLength(64).IsRequired();
            e.Property(x => x.ApprovedBy).HasMaxLength(64);
            e.Property(x => x.TotalNet).HasPrecision(18, 2);
            e.HasIndex(x => x.Period);
        });

        b.Entity<PayrollItem>(e =>
        {
            e.ToTable("PayrollItems");
            e.Property(x => x.EmployeeName).HasMaxLength(128).IsRequired();
            e.Property(x => x.BaseSalary).HasPrecision(18, 2);
            e.Property(x => x.Deductions).HasPrecision(18, 2);
            e.Property(x => x.Advances).HasPrecision(18, 2);
            e.Property(x => x.Net).HasPrecision(18, 2);
            e.HasIndex(x => x.RunId);
            e.HasIndex(x => x.EmployeeId);
            // المفتاح الأجنبي الصريح يمنع EF من إنشاء عمود ظل PayrollRunId غير موجود في الجدول.
            e.HasOne<PayrollRun>().WithMany(r => r.Items).HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<EmployeeAdvance>(e =>
        {
            e.ToTable("EmployeeAdvances");
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Note).HasMaxLength(256);
            e.HasIndex(x => x.EmployeeId);
        });

        b.Entity<Supervisor>(e =>
        {
            e.ToTable("Supervisors");
            e.Property(x => x.FullName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(32).IsRequired();
            e.Property(x => x.Pay).HasPrecision(18, 2);
            e.HasIndex(x => x.OfficeId);
        });

        b.Entity<Customer>(e =>
        {
            e.ToTable("Customers");
            e.Property(x => x.FullName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(32).IsRequired();
            e.Property(x => x.StationName).HasMaxLength(128);
            e.Property(x => x.Note).HasMaxLength(256);
            e.HasIndex(x => x.OfficeId);
            e.HasIndex(x => x.Phone);
        });

        b.Entity<Station>(e =>
        {
            e.ToTable("Stations");
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Governorate).HasMaxLength(64);
            e.HasIndex(x => x.Name);
        });

        b.Entity<Expense>(e =>
        {
            e.ToTable("Expenses");
            e.Property(x => x.Category).HasMaxLength(32).IsRequired();
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Note).HasMaxLength(256);
            e.Property(x => x.ReferenceNumber).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.OfficeId);
            e.HasIndex(x => x.OccurredAtUtc);
        });

        b.Entity<Route>(e =>
        {
            e.ToTable("Routes");
            e.Property(x => x.Fare).HasPrecision(18, 2);
            e.Property(x => x.Hours).HasPrecision(9, 2);
            e.HasIndex(x => new { x.FromStationId, x.ToStationId });
        });

        b.Entity<Supplier>(e =>
        {
            e.ToTable("Suppliers");
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.Name);
        });

        b.Entity<PurchaseInvoice>(e =>
        {
            e.ToTable("PurchaseInvoices");
            e.Property(x => x.Total).HasPrecision(18, 2);
            e.HasIndex(x => x.SupplierId);
        });

        b.Entity<SupplierPayment>(e =>
        {
            e.ToTable("SupplierPayments");
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasIndex(x => x.SupplierId);
        });

        b.Entity<Part>(e =>
        {
            e.ToTable("Parts");
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Code).HasMaxLength(64);
            e.Property(x => x.UnitPrice).HasPrecision(18, 2);
            e.HasIndex(x => x.Name);
        });

        b.Entity<PartMove>(e =>
        {
            e.ToTable("PartMoves");
            e.Property(x => x.Type).HasMaxLength(8).IsRequired();
            e.Property(x => x.Note).HasMaxLength(256);
            e.HasIndex(x => x.PartId);
        });

        b.Entity<Shipment>(e =>
        {
            e.ToTable("Shipments");
            e.Property(x => x.Code).HasMaxLength(40).IsRequired();
            e.Property(x => x.SenderName).HasMaxLength(128).IsRequired();
            e.Property(x => x.SenderPhone).HasMaxLength(32);
            e.Property(x => x.ReceiverName).HasMaxLength(128).IsRequired();
            e.Property(x => x.ReceiverPhone).HasMaxLength(32);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Note).HasMaxLength(256);
            e.HasIndex(x => x.Code);
        });

        b.Entity<AgentWalletEntry>(e =>
        {
            e.ToTable("AgentWalletEntries");
            e.Property(x => x.Kind).HasMaxLength(16).IsRequired();
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Reference).HasMaxLength(60);
            e.Property(x => x.Note).HasMaxLength(256);
            e.Property(x => x.ByUser).HasMaxLength(120);
            e.HasIndex(x => new { x.AgentId, x.AtUtc });
        });

        b.Entity<ShipmentStatusLog>(e =>
        {
            e.ToTable("ShipmentStatusLogs");
            e.Property(x => x.Status).HasMaxLength(24).IsRequired();
            e.Property(x => x.ByUser).HasMaxLength(120).IsRequired();
            e.Property(x => x.Note).HasMaxLength(256);
            e.HasIndex(x => new { x.ShipmentId, x.AtUtc });
        });

        b.Entity<AuditLog>(e =>
        {
            e.ToTable("AuditLogs");
            e.Property(x => x.UserName).HasMaxLength(64).IsRequired();
            e.Property(x => x.RoleName).HasMaxLength(32).IsRequired();
            e.Property(x => x.Action).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityId).HasMaxLength(64);
            e.Property(x => x.Details).HasMaxLength(1024).IsRequired();
            e.Property(x => x.Machine).HasMaxLength(256);
            e.HasIndex(x => x.OccurredAtUtc);
        });
    }

    public DbSet<SeatWaitlist> SeatWaitlists => Set<SeatWaitlist>();

    public DbSet<CompanyContract> CompanyContracts => Set<CompanyContract>();
    public DbSet<LostItem> LostItems => Set<LostItem>();
    public DbSet<EmployeeDeduction> EmployeeDeductions => Set<EmployeeDeduction>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
    public DbSet<LoyaltyPoint> LoyaltyPoints => Set<LoyaltyPoint>();
    public DbSet<CompanyContractCharge> CompanyContractCharges => Set<CompanyContractCharge>();

    /// <summary>محفظة رصيد الراكب وحركاتها (طلب المالك ٢٦ ديسمبر).</summary>
    public DbSet<PassengerWallet> PassengerWallets => Set<PassengerWallet>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<PreTripCheck> PreTripChecks => Set<PreTripCheck>();
    public DbSet<PreTripCheckItem> PreTripCheckItems => Set<PreTripCheckItem>();
    public DbSet<OfficeMessage> OfficeMessages => Set<OfficeMessage>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<ChatReadState> ChatReadStates => Set<ChatReadState>();
    public DbSet<OfficeMessageRead> OfficeMessageReads => Set<OfficeMessageRead>();
    public DbSet<SeatRequest> SeatRequests => Set<SeatRequest>();
    public DbSet<Announcement> Announcements => Set<Announcement>();
    public DbSet<AnnouncementRead> AnnouncementReads => Set<AnnouncementRead>();
    public DbSet<TripComment> TripComments => Set<TripComment>();
    public DbSet<TripNotice> TripNotices => Set<TripNotice>();
    public DbSet<PassengerDelayNotice> PassengerDelayNotices => Set<PassengerDelayNotice>();
    public DbSet<PetroAppBalance> PetroAppBalances => Set<PetroAppBalance>();
    public DbSet<Camera> Cameras => Set<Camera>();
    public DbSet<SupportRequest> SupportRequests => Set<SupportRequest>();

    /// <summary>سطور الأخطاء — لبطاقة «حال النظام» (طلب المالك ٢٧ ديسمبر).</summary>
    public DbSet<CodeBus.Core.Domain.ErrorLog> ErrorLogs => Set<CodeBus.Core.Domain.ErrorLog>();

    /// <summary>تنبيهات الحركات الحساسة للمالك (الفكرة ٢، أمر المالك ٢٧ ديسمبر).</summary>
    public DbSet<OwnerAlert> OwnerAlerts => Set<OwnerAlert>();

    /// <summary>أيام مقفولة بعد التقفيل (الفكرة ٤).</summary>
    public DbSet<DayLock> DayLocks => Set<DayLock>();

    /// <summary>وضع القراءة فقط التلقائي للمكاتب (البند ٣) — إغلاق البيع وفتحه بيد المالك.</summary>
    public DbSet<OfficeReadOnly> OfficeReadOnlys => Set<OfficeReadOnly>();
    public DbSet<OfficeReadOnlyCheck> OfficeReadOnlyChecks => Set<OfficeReadOnlyCheck>();

    /// <summary>أجهزة تتبّع eTrack المربوطة بالحافلات (أمر المالك ٢٧ ديسمبر).</summary>
    public DbSet<TrackingDevice> TrackingDevices => Set<TrackingDevice>();

    /// <summary>مسودات الحجز (البند ١٩): نص محفوظ لصاحبه، بلا تذكرة وبلا أثر مالي.</summary>
    public DbSet<BookingDraft> BookingDrafts => Set<BookingDraft>();
    public DbSet<PreventivePlan> PreventivePlans => Set<PreventivePlan>();
    public DbSet<Tire> Tires => Set<Tire>();
}
