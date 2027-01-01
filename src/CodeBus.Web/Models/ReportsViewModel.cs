using CodeBus.Core.Domain;
using CodeBus.Core.Services;

namespace CodeBus.Web.Models;

public sealed class ReportsViewModel
{
    public string Type { get; set; } = "daily";
    public IReadOnlyList<Office> Offices { get; set; } = Array.Empty<Office>();
    public int? OfficeId { get; set; }
    public bool CanChooseOffice { get; set; }
    public string Date { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string? Error { get; set; }
    public TreasuryDayReport? Treasury { get; set; }
    public OfficeSalesReport? Sales { get; set; }

    /// <summary>البند ٨٢: إيراد الشحن في التقارير — شحنات اليوم وأجورها والمحصَّل منها.</summary>
    public ShipmentRevenueDay? ShipmentRevenue { get; set; }
}
