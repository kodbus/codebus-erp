namespace CodeBus.Web.Models;

/// <summary>شاشة «التقارير» كالقديمة (V.reports): تبويبات ومدى تاريخ ومؤشرات ورسم وجدول.</summary>
public sealed class ReportsOverviewViewModel
{
    public string Tab { get; init; } = "sum";
    public string From { get; init; } = string.Empty;
    public string To { get; init; } = string.Empty;

    /// <summary>البطاقات الثماني: الوارد النقدي · الوارد محفظة/إنستاباي · المنصرف النقدي · المنصرف غير النقدي · صافي الحركة · رصيد الخزينة · الرحلات/الركاب · متوسط الإشغال.</summary>
    public decimal CashIn { get; init; }
    public decimal NonCashIn { get; init; }
    public decimal CashOut { get; init; }
    public decimal NonCashOut { get; init; }
    public decimal CashBalance { get; init; }
    public int TripCount { get; init; }
    public int PassengerCount { get; init; }
    public int OccupancyPercent { get; init; }

    /// <summary>الرسم اليومي: تاريخ ← (وارد، منصرف).</summary>
    public IReadOnlyList<DailyPoint> Daily { get; init; } = Array.Empty<DailyPoint>();
    public decimal DailyMax { get; init; } = 1m;

    /// <summary>جدول «الوارد والمنصرف حسب البند وطريقة الدفع».</summary>
    public IReadOnlyList<ItemMethodRow> ByItem { get; init; } = Array.Empty<ItemMethodRow>();
    public decimal TotalIn { get; init; }
    public decimal TotalOut { get; init; }

    /// <summary>تبويب «الرحلات والأداء» (القديمة: V.reports + repData).</summary>
    public TripTab Trips { get; set; } = new();

    /// <summary>تبويب «الخزينة»: حركة الفترة لكل خزنة، وأرصدة الخزائن الآن، ولكل مكتب، ولكل بند.</summary>
    public IReadOnlyList<CashBoxRow> CashBoxes { get; init; } = Array.Empty<CashBoxRow>();
    public IReadOnlyList<NamedRow> CashOffices { get; init; } = Array.Empty<NamedRow>();
    public IReadOnlyList<NamedRow> CashItems { get; init; } = Array.Empty<NamedRow>();
    public decimal CashPeriodIn { get; init; }
    public decimal CashPeriodOut { get; init; }
    public decimal CashBoxesTotal { get; init; }

    public sealed record CashBoxRow(string Name, string Office, decimal Opening, decimal In, decimal Out, decimal Balance);

    /// <summary>تبويب «العملاء»: نفس أعمار ديون العملاء المستخدمة في القوائم المالية (لا نسخة ثانية).</summary>
    public IReadOnlyList<AgeingRow> Ageing { get; init; } = Array.Empty<AgeingRow>();
    public decimal AgeingTotal { get; init; }
    public int AgeingCount { get; init; }
    public int CustomersCount { get; init; }
    public sealed record AgeingRow(string Label, decimal Amount, int Count);

    /// <summary>تبويب «المخزون»: أرصدة قطع الغيار وقيمتها والحد الأدنى وحركة الفترة.</summary>
    public IReadOnlyList<StockRow> Stock { get; init; } = Array.Empty<StockRow>();
    public decimal StockValue { get; init; }
    public int StockCount { get; init; }
    public int StockLowCount { get; init; }
    public int StockMovesInPeriod { get; init; }
    public sealed record StockRow(string Name, string Code, int Qty, int MinQty, decimal UnitPrice, decimal Value, bool Low);

    /// <summary>تبويب «المرتبات»: تشغيلات المرتبات المسجَّلة (نفس بيانات شاشة المرتبات).</summary>
    public IReadOnlyList<PayrollRow> Payroll { get; init; } = Array.Empty<PayrollRow>();
    public decimal PayrollTotalNet { get; init; }
    public sealed record PayrollRow(string Period, string Status, int Employees, decimal Net, string? ApprovedBy);

    /// <summary>تبويب «الصعود والنزول»: توزيع ركاب الفترة على محطات الصعود والنزول، ولكل رحلة.</summary>
    public IReadOnlyList<StationRow> BoardStations { get; init; } = Array.Empty<StationRow>();
    public IReadOnlyList<StationRow> AlightStations { get; init; } = Array.Empty<StationRow>();
    public IReadOnlyList<TripStationsRow> TripStations { get; init; } = Array.Empty<TripStationsRow>();
    public int BoardingTickets { get; init; }
    public sealed record StationRow(string Name, int Count, string? FirstTime, string? LastTime);
    public sealed record TripStationsRow(string Line, string Departure, int Tickets, string TopBoard, string TopAlight);
    public sealed record NamedRow(string Name, decimal In, decimal Out);

    public sealed record DailyPoint(string Date, decimal In, decimal Out);
    public sealed record ItemMethodRow(string Item, string Method, decimal In, decimal Out);
}

/// <summary>أرقام تبويب الرحلات والأداء.</summary>
public sealed class TripTab
{
    public int TripCount { get; init; }
    public int PassengerCount { get; init; }
    public int OccupancyPercent { get; init; }
    public decimal Revenue { get; init; }
    public decimal Cost { get; init; }
    public decimal GeneralExpenses { get; init; }
    public decimal Maintenance { get; init; }
    public decimal Refunds { get; init; }
    public decimal Net => Revenue - Cost - GeneralExpenses - Maintenance;

    public IReadOnlyList<TripRow> Rows { get; init; } = Array.Empty<TripRow>();
    public IReadOnlyList<GroupRow> ByDriver { get; init; } = Array.Empty<GroupRow>();
    public IReadOnlyList<GroupRow> BySupervisor { get; init; } = Array.Empty<GroupRow>();
    public IReadOnlyList<GroupRow> ByRoute { get; init; } = Array.Empty<GroupRow>();
    public IReadOnlyList<GroupRow> ByBus { get; init; } = Array.Empty<GroupRow>();

    public sealed record TripRow(string Date, string Line, int Sold, int Seats, int Bags, int SubPassengers,
        decimal Revenue, decimal Fuel, decimal Wages, decimal Other)
    {
        public decimal Net => Revenue - Fuel - Wages - Other;
    }

    public sealed record GroupRow(string Name, int Trips, int Passengers, int Seats, decimal Revenue, decimal Cost, decimal Wages)
    {
        public int Occupancy => Seats > 0 ? (int)Math.Round(Passengers * 100.0 / Seats) : 0;
        public decimal Net => Revenue - Cost;
    }
}
