namespace CodeBus.Web.Models;

/// <summary>التقرير الشهري — نسخة القديمة (V.mrep): إيراد ومصروف كل مكتب، وعمولة كل سائق، لشهر كامل.</summary>
public sealed class MonthlyReportViewModel
{
    public string Month { get; init; } = "";
    public DateTime FromLocal { get; init; }
    public DateTime ToLocal { get; init; }
    public int TripsCount { get; init; }
    public int TicketsCount { get; init; }

    public decimal CashIn { get; init; }
    public decimal CashOut { get; init; }
    public decimal WalletIn { get; init; }
    public decimal WalletOut { get; init; }
    public decimal InstaIn { get; init; }
    public decimal InstaOut { get; init; }
    public decimal TotalIn => CashIn + WalletIn + InstaIn;
    public decimal TotalOut => CashOut + WalletOut + InstaOut;

    public IReadOnlyList<OfficeRow> Offices { get; init; } = Array.Empty<OfficeRow>();
    public OfficeRow Totals { get; init; } = new("الإجمالي");
    public IReadOnlyList<DriverRow> Drivers { get; init; } = Array.Empty<DriverRow>();
    public IReadOnlyList<NonCashRow> NonCash { get; init; } = Array.Empty<NonCashRow>();
    /// <summary>قسم الصيانة في الشهر (الدفعة د): التذاكر وتكاليفها والحافلات المتأثرة وأكثر عطل.</summary>
    public CodeBus.Core.Services.MaintenanceMonthSummary.Row Maintenance { get; init; }
        = new(0, 0, 0, 0m, 0m, 0m, 0, "—");

    /// <summary>إجماليات الشهر من اليومية (نفس مصدر الدفاتر) — للمطابقة مع التقرير.</summary>
    public decimal JournalRevenue { get; init; }
    public decimal JournalExpense { get; init; }
    public int JournalEntries { get; init; }
    public decimal NonCashIn => WalletIn + InstaIn;
    public decimal NonCashOut => WalletOut + InstaOut;

    public sealed class OfficeRow
    {
        public OfficeRow(string name) => Name = name;
        public string Name { get; set; }
        public int Trips { get; set; }
        public int Pax { get; set; }
        public decimal CashRevenue { get; set; }
        public decimal NonCashRevenue { get; set; }
        public decimal CashExpense { get; set; }
        public decimal NonCashExpense { get; set; }
        public decimal Wages { get; set; }
        public decimal Net => CashRevenue + NonCashRevenue - CashExpense - NonCashExpense - Wages;
    }

    public sealed class DriverRow
    {
        public string Name { get; init; } = "غير محدد";
        public int Trips { get; init; }
        public int Pax { get; init; }
        public decimal Revenue { get; init; }
        public decimal Wage { get; init; }
        public decimal Commission => Revenue > 0 ? Math.Round(Wage / Revenue * 100, 1) : 0m;
    }

    public sealed record NonCashRow(DateTime OccurredAtUtc, string Kind, string Note, string Method, decimal In, decimal Out);
}
