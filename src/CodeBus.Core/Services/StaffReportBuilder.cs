using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>صف في تقرير الموظفين.</summary>
public sealed record StaffReportRow(string Name, int Tickets, int Cancelled, decimal Due, decimal Collected, decimal Remitted)
{
    public decimal Balance => Due - Remitted;
    /// <summary>تفصيل الحصيلة بطريقة الدفع (القديمة: stfRows/m.cash..m.unk).</summary>
    public decimal Cash { get; init; }
    public decimal Wallet { get; init; }
    public decimal Insta { get; init; }
    public decimal Other { get; init; }
    /// <summary>لم يقبضه من العملاء = المستحق − المدفوع على تذاكر الموظف.</summary>
    public decimal Uncollected { get; init; }
    public int TripId { get; init; }
}

/// <summary>بناء تقرير الموظفين من التذاكر والتحصيلات — منطق خالص قابل للاختبار.</summary>
public static class StaffReportBuilder
{
    public static IReadOnlyList<StaffReportRow> Build(
        IEnumerable<Ticket> tickets, IEnumerable<EmployeeRemittance> remittances, Func<int, string> nameOf)
    {
        var remits = (remittances ?? Enumerable.Empty<EmployeeRemittance>()).Where(r => r.Kind == "t").ToList();
        return (tickets ?? Enumerable.Empty<Ticket>())
            .GroupBy(t => t.IssuedByUserId)
            .Select(g =>
            {
                var live = g.Where(x => x.Status != TicketStatus.Cancelled).ToList();
                // كل طريقة دفع من مبلغها المسجل على التذكرة (نقدي/محفظة/إنستاباي)، والاشتراك في «غير ذلك».
                decimal Paid(Func<string, bool> pick) => live
                    .Where(x => x.PaidCash == 0 && x.PaidWallet == 0 && x.PaidInsta == 0 && x.PaidSub == 0
                                && pick((x.PayMethod ?? "cash").ToLowerInvariant()))
                    .Sum(x => x.PaidAmount);
                var cash = live.Sum(x => x.PaidCash) + Paid(m => m is "cash" or "");
                var wallet = live.Sum(x => x.PaidWallet) + Paid(m => m == "wallet");
                var insta = live.Sum(x => x.PaidInsta) + Paid(m => m == "insta");
                var other = live.Sum(x => x.PaidSub) + Paid(m => m is not ("cash" or "wallet" or "insta" or ""));
                return new StaffReportRow(
                    nameOf(g.Key),
                    live.Count,
                    g.Count(x => x.Status == TicketStatus.Cancelled),
                    live.Sum(x => x.Price - x.Discount),
                    live.Sum(x => x.PaidAmount),
                    remits.Where(r => r.UserId == g.Key).Sum(r => r.Amount))
                {
                    Cash = cash, Wallet = wallet, Insta = insta, Other = other,
                    Uncollected = live.Sum(x => Math.Max(0, x.Price - x.Discount - x.PaidAmount))
                };
            })
            .OrderByDescending(r => r.Collected)
            .ToList();
    }
}
