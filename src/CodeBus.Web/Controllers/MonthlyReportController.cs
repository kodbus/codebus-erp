using System.Text;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// «التقرير الشهري» — نسخة القديمة (V.mrep): إيراد ومصروف كل مكتب، وعمولة كل سائق، لشهر كامل،
/// مع تصدير Excel/CSV وطباعة.
/// </summary>
[Authorize]
public class MonthlyReportController : Controller
{
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public MonthlyReportController(CodeBus.Core.Data.CodeBusDbContext db) => _db = db;

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(string? month, CancellationToken ct = default)
    {
        var vm = await BuildAsync(month, ct);
        return View(vm);
    }

    /// <summary>تصدير Excel (جدول HTML بامتداد xls) — كما في القديمة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Excel(string? month, CancellationToken ct = default)
    {
        var vm = await BuildAsync(month, ct);
        var sb = new StringBuilder();
        sb.Append("<html dir=\"rtl\"><head><meta charset=\"utf-8\"></head><body><table border=\"1\">");
        void Row(params object[] cells)
        {
            sb.Append("<tr>");
            foreach (var c in cells) sb.Append("<td>").Append(System.Net.WebUtility.HtmlEncode(c?.ToString() ?? "")).Append("</td>");
            sb.Append("</tr>");
        }
        Row("الشهر", "المكتب", "رحلات", "ركاب", "إيراد نقدي", "إيراد محفظة/إنستاباي", "مصروف نقدي", "مصروف غير نقدي", "الأجور", "الصافي");
        foreach (var r in vm.Offices)
            Row(vm.Month, r.Name, r.Trips, r.Pax, r.CashRevenue, r.NonCashRevenue, r.CashExpense, r.NonCashExpense, r.Wages, r.Net);
        var t = vm.Totals;
        Row(vm.Month, "الإجمالي", t.Trips, t.Pax, t.CashRevenue, t.NonCashRevenue, t.CashExpense, t.NonCashExpense, t.Wages, t.Net);
        Row();
        Row("حسب طريقة الدفع", "وارد", "منصرف", "الصافي");
        Row("نقدي", vm.CashIn, vm.CashOut, vm.CashIn - vm.CashOut);
        Row("محفظة إلكترونية", vm.WalletIn, vm.WalletOut, vm.WalletIn - vm.WalletOut);
        Row("إنستاباي", vm.InstaIn, vm.InstaOut, vm.InstaIn - vm.InstaOut);
        Row("الإجمالي", vm.TotalIn, vm.TotalOut, vm.TotalIn - vm.TotalOut);
        Row();
        Row("عمولة كل سائق", "رحلات", "ركاب", "إيراد", "أجرة", "النسبة %");
        foreach (var d in vm.Drivers) Row(d.Name, d.Trips, d.Pax, d.Revenue, d.Wage, d.Commission.ToString("0.0"));
        Row();
        Row("الصيانة في الشهر", "تذاكر", "مفتوحة", "مغلقة", "أجرة", "قطع", "مصاريف", "الإجمالي", "حافلات", "أكثر عطل");
        Row("", vm.Maintenance.Tickets, vm.Maintenance.Open, vm.Maintenance.Closed, vm.Maintenance.Labor,
            vm.Maintenance.Parts, vm.Maintenance.Docs, vm.Maintenance.Total, vm.Maintenance.Buses, vm.Maintenance.TopFault);
        sb.Append("</table></body></html>");
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "application/vnd.ms-excel", "كود-باص-التقرير-الشهري-" + vm.Month + ".xls");
    }

    /// <summary>تصدير CSV بنفس أعمدة القديمة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Csv(string? month, CancellationToken ct = default)
    {
        var vm = await BuildAsync(month, ct);
        static string Q(object? v) => "\"" + (v?.ToString() ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.Append('\uFEFF');
        void Row(params object[] cells) => sb.AppendLine(string.Join(",", cells.Select(Q)));
        Row("الشهر", "المكتب", "رحلات", "ركاب", "إيراد نقدي", "إيراد محفظة/إنستاباي", "مصروف نقدي", "مصروف غير نقدي", "الأجور", "الصافي");
        foreach (var r in vm.Offices)
            Row(vm.Month, r.Name, r.Trips, r.Pax, r.CashRevenue, r.NonCashRevenue, r.CashExpense, r.NonCashExpense, r.Wages, r.Net);
        var t = vm.Totals;
        Row(vm.Month, "الإجمالي", t.Trips, t.Pax, t.CashRevenue, t.NonCashRevenue, t.CashExpense, t.NonCashExpense, t.Wages, t.Net);
        Row();
        Row("حسب طريقة الدفع", "وارد", "منصرف", "الصافي");
        Row("نقدي", vm.CashIn, vm.CashOut, vm.CashIn - vm.CashOut);
        Row("محفظة إلكترونية", vm.WalletIn, vm.WalletOut, vm.WalletIn - vm.WalletOut);
        Row("إنستاباي", vm.InstaIn, vm.InstaOut, vm.InstaIn - vm.InstaOut);
        Row("الإجمالي", vm.TotalIn, vm.TotalOut, vm.TotalIn - vm.TotalOut);
        Row();
        Row("عمولة كل سائق", "رحلات", "ركاب", "إيراد", "أجرة", "النسبة %");
        foreach (var d in vm.Drivers) Row(d.Name, d.Trips, d.Pax, d.Revenue, d.Wage, d.Commission.ToString("0.0"));
        Row();
        Row("الصيانة في الشهر", "تذاكر", "مفتوحة", "مغلقة", "أجرة", "قطع", "مصاريف", "الإجمالي", "حافلات", "أكثر عطل");
        Row("", vm.Maintenance.Tickets, vm.Maintenance.Open, vm.Maintenance.Closed, vm.Maintenance.Labor,
            vm.Maintenance.Parts, vm.Maintenance.Docs, vm.Maintenance.Total, vm.Maintenance.Buses, vm.Maintenance.TopFault);
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", "كود-باص-التقرير-الشهري-" + vm.Month + ".csv");
    }

    private async Task<MonthlyReportViewModel> BuildAsync(string? month, CancellationToken ct)
    {
        var todayCairo = Fmt.ToCairo(DateTime.UtcNow).Date;
        var m = string.IsNullOrWhiteSpace(month) || month!.Length < 7 ? todayCairo.ToString("yyyy-MM") : month!.Substring(0, 7);
        if (!DateTime.TryParseExact(m + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var first)) first = new DateTime(todayCairo.Year, todayCairo.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var startUtc = Fmt.FromCairo(first);
        var endUtc = Fmt.FromCairo(last.AddDays(1));

        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct)).Select(o => new { o.Id, o.Name }).ToList();
        var officeName = offices.ToDictionary(o => o.Id, o => o.Name);

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.Status != TripStatus.Cancelled && t.DepartureAtUtc >= startUtc && t.DepartureAtUtc < endUtc)
            .Select(t => new { t.Id, t.OfficeId, t.DriverPay, t.SupervisorPay, t.DriverId })
            .ToListAsync(ct);
        var tripIds = trips.Select(t => t.Id).ToHashSet();
        var tripOffice = trips.ToDictionary(t => t.Id, t => t.OfficeId);

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status != TicketStatus.Cancelled && t.TripId != 0)
            .Select(t => new { t.Id, t.TripId, t.PaidAmount, t.PaidCash, t.PaidWallet, t.PaidInsta, t.PaidSub, t.PayMethod, t.PassengerName, t.IssuedAtUtc })
            .ToListAsync(ct);
        tickets = tickets.Where(t => tripIds.Contains(t.TripId)).ToList();

        var expenses = await _db.Expenses.AsNoTracking()
            .Where(e => e.OccurredAtUtc >= startUtc && e.OccurredAtUtc < endUtc && e.ReversedAtUtc == null)
            .Select(e => new { e.Id, e.OfficeId, e.Amount, e.Category, e.Note, e.OccurredAtUtc })
            .ToListAsync(ct);
        var maintTickets = await _db.MaintenanceTickets.AsNoTracking()
            .Where(t => t.OpenedAtUtc >= startUtc && t.OpenedAtUtc < endUtc && t.HiddenAtUtc == null)
            .ToListAsync(ct);
        var maint = MaintenanceMonthSummary.Build(maintTickets);
        var fuel = await _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null)
            .Where(f => f.Date >= first && f.Date < last.AddDays(1))
            .Select(f => new { f.Id, f.OfficeId, f.Cost, f.Note, f.Date })
            .ToListAsync(ct);

        var rows = new Dictionary<int, MonthlyReportViewModel.OfficeRow>();
        MonthlyReportViewModel.OfficeRow R(int? officeId)
        {
            var key = officeId ?? 0;
            if (!rows.TryGetValue(key, out var r))
                rows[key] = r = new MonthlyReportViewModel.OfficeRow(officeName.TryGetValue(key, out var n) ? n : "—");
            return r;
        }

        foreach (var t in trips) { var r = R(t.OfficeId); r.Trips++; r.Wages += t.DriverPay + t.SupervisorPay; }

        decimal cashIn = 0, walletIn = 0, instaIn = 0, cashOut = 0, walletOut = 0, instaOut = 0;
        var nonCash = new List<MonthlyReportViewModel.NonCashRow>();
        foreach (var t in tickets)
        {
            // كل طريقة دفع تُفصل في التقرير الشهري حتى لو كانت في تذكرة واحدة.
            var method = (t.PayMethod ?? "cash").Trim().ToLowerInvariant();
            var r = R(tripOffice.TryGetValue(t.TripId, out var oid) ? oid : null);
            r.Pax++;
            var cashPart = t.PaidCash;
            var walletPart = t.PaidWallet;
            var instaPart = t.PaidInsta;
            var subPart = t.PaidSub;
            if (cashPart == 0 && walletPart == 0 && instaPart == 0 && subPart == 0)
            {
                // تذكرة قديمة قبل فصل الخانات: تُنسب لطريقتها المعروفة.
                switch (method)
                {
                    case "wallet": walletPart = t.PaidAmount; break;
                    case "insta": instaPart = t.PaidAmount; break;
                    case "sub": subPart = t.PaidAmount; break;
                    default: cashPart = t.PaidAmount; break;
                }
            }
            if (cashPart > 0) { r.CashRevenue += cashPart; cashIn += cashPart; }
            if (walletPart > 0)
            {
                r.NonCashRevenue += walletPart; walletIn += walletPart;
                nonCash.Add(new MonthlyReportViewModel.NonCashRow(t.IssuedAtUtc, "تذكرة", t.PassengerName ?? "", "محفظة إلكترونية", walletPart, 0));
            }
            if (instaPart > 0)
            {
                r.NonCashRevenue += instaPart; instaIn += instaPart;
                nonCash.Add(new MonthlyReportViewModel.NonCashRow(t.IssuedAtUtc, "تذكرة", t.PassengerName ?? "", "إنستاباي", instaPart, 0));
            }
            if (subPart > 0)
            {
                r.NonCashRevenue += subPart;
                nonCash.Add(new MonthlyReportViewModel.NonCashRow(t.IssuedAtUtc, "تذكرة", t.PassengerName ?? "", "اشتراك", subPart, 0));
            }
        }
        foreach (var e in expenses)
        {
            var r = R(e.OfficeId);
            r.CashExpense += e.Amount; cashOut += e.Amount;
        }
        foreach (var f in fuel)
        {
            var r = R(f.OfficeId);
            r.CashExpense += f.Cost; cashOut += f.Cost;
        }

        var totals = new MonthlyReportViewModel.OfficeRow("الإجمالي");
        foreach (var r in rows.Values)
        {
            totals.Trips += r.Trips; totals.Pax += r.Pax;
            totals.CashRevenue += r.CashRevenue; totals.NonCashRevenue += r.NonCashRevenue;
            totals.CashExpense += r.CashExpense; totals.NonCashExpense += r.NonCashExpense;
            totals.Wages += r.Wages;
        }

        var drivers = await _db.Drivers.AsNoTracking().Select(d => new { d.Id, d.FullName }).ToListAsync(ct);
        var driverName = drivers.ToDictionary(d => d.Id, d => d.FullName);
        var ticketsByTrip = tickets.GroupBy(t => t.TripId).ToDictionary(g => g.Key, g => new { Paid = g.Sum(x => x.PaidAmount), Pax = g.Count() });
        var drv = new Dictionary<int, (int Trips, int Pax, decimal Rev, decimal Wage)>();
        foreach (var t in trips)
        {
            var key = t.DriverId ?? 0;
            drv.TryGetValue(key, out var v);
            var tk = ticketsByTrip.TryGetValue(t.Id, out var x) ? x : null;
            drv[key] = (v.Trips + 1, v.Pax + (tk?.Pax ?? 0), v.Rev + (tk?.Paid ?? 0), v.Wage + t.DriverPay);
        }
        var driverRows = drv.Select(kv => new MonthlyReportViewModel.DriverRow
        {
            Name = kv.Key != 0 && driverName.TryGetValue(kv.Key, out var nm) ? nm : "غير محدد",
            Trips = kv.Value.Trips, Pax = kv.Value.Pax, Revenue = kv.Value.Rev, Wage = kv.Value.Wage
        }).OrderByDescending(x => x.Revenue).ToList();

        var clock = new CodeBus.Core.Services.SystemClock();
        var journalTotals = await new CodeBus.Core.Services.AccountingService(_db, clock,
                new CodeBus.Core.Services.AuditService(_db, clock), new CodeBus.Core.Services.SettingsService(_db))
            .JournalTotalsAsync(first.ToString("yyyy-MM-dd"), last.ToString("yyyy-MM-dd"), ct);

        return new MonthlyReportViewModel
        {
            Maintenance = maint,
            Month = m,
            FromLocal = first,
            ToLocal = last,
            TripsCount = trips.Count,
            TicketsCount = tickets.Count,
            CashIn = cashIn, CashOut = cashOut,
            WalletIn = walletIn, WalletOut = walletOut,
            InstaIn = instaIn, InstaOut = instaOut,
            Offices = rows.Values.OrderByDescending(r => r.CashRevenue + r.NonCashRevenue).ToList(),
            Totals = totals,
            Drivers = driverRows,
            NonCash = nonCash.OrderByDescending(x => x.OccurredAtUtc).ToList(),
            // مطابقة التقرير مع اليومية: التقرير تشغيلي (لكل مكتب وسائق)، واليومية هي المصدر المحاسبي.
            JournalRevenue = journalTotals.Revenue,
            JournalExpense = journalTotals.Expense,
            JournalEntries = journalTotals.Entries
        };
    }
}
