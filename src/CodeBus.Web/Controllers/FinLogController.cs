using System.Text;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// «السجل المالي» — نسخة القديمة (V.finlog): كل حركة خزينة أو مصروف، من أنشأها ومتى ونوعها ومبلغها،
/// بفلاتر التاريخ والنوع والمستخدم وتصدير CSV.
/// </summary>
[Authorize]
public class FinLogController : Controller
{
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public FinLogController(CodeBus.Core.Data.CodeBusDbContext db) => _db = db;

    /// <summary>صف في السجل المالي.</summary>
    public sealed record FinLogRow(int Id, string Source, DateTime OccurredAtUtc, string Kind, string Cat,
        string Dir, decimal Amount, string Who, string Note);

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(string? f, string? t, string? k, string? u, CancellationToken ct = default)
    {
        var all = await LoadAllAsync(ct);
        var rows = Filter(all, f, t, k, u);
        ViewData["From"] = f ?? "";
        ViewData["To"] = t ?? "";
        ViewData["Kind"] = string.IsNullOrWhiteSpace(k) ? "all" : k;
        ViewData["User"] = u ?? "";
        ViewData["Users"] = all.Select(r => r.Who).Where(w => w.Length > 0).Distinct().OrderBy(w => w).ToList();
        ViewData["Today"] = Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd");
        return View(rows);
    }

    /// <summary>تصدير CSV بنفس أعمدة القديمة وبنفس اسم الملف.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Csv(string? f, string? t, string? k, string? u, CancellationToken ct = default)
    {
        var rows = Filter(await LoadAllAsync(ct), f, t, k, u);
        static string Q(object? v) => "\"" + (v?.ToString() ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.Append('\uFEFF');
        sb.AppendLine(string.Join(",", new[] { "التاريخ", "الوقت", "النوع", "البند", "الاتجاه", "المبلغ", "المستخدم", "البيان" }.Select(Q)));
        foreach (var r in rows)
        {
            var cairo = Fmt.ToCairo(r.OccurredAtUtc);
            sb.AppendLine(string.Join(",", new object?[]
            {
                cairo.ToString("dd/MM/yyyy"), Fmt.Time12(r.OccurredAtUtc), r.Kind, r.Cat, r.Dir,
                r.Amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), r.Who, r.Note
            }.Select(Q)));
        }
        var name = "كود-باص-السجل-المالي-" + Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd") + ".csv";
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", name);
    }

    private static IEnumerable<FinLogRow> Filter(IEnumerable<FinLogRow> all, string? f, string? t, string? k, string? u)
    {
        var rows = all;
        if (!string.IsNullOrWhiteSpace(f) && DateTime.TryParseExact(f!.Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var from))
            rows = rows.Where(r => Fmt.ToCairo(r.OccurredAtUtc).Date >= from.Date);
        if (!string.IsNullOrWhiteSpace(t) && DateTime.TryParseExact(t!.Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var to))
            rows = rows.Where(r => Fmt.ToCairo(r.OccurredAtUtc).Date <= to.Date);
        if (k == "cash") rows = rows.Where(r => r.Source == "cash");
        else if (k == "exp") rows = rows.Where(r => r.Source == "exp");
        if (!string.IsNullOrWhiteSpace(u)) rows = rows.Where(r => r.Who == u);
        return rows.OrderByDescending(r => r.OccurredAtUtc).ToList();
    }

    private async Task<List<FinLogRow>> LoadAllAsync(CancellationToken ct)
    {
        var roles = await _db.Users.AsNoTracking().Select(x => new { x.Id, x.Role }).ToListAsync(ct);
        var roleOf = roles.ToDictionary(x => x.Id, x => x.Role.Ar());

        // حركات الخزينة: صفوف المصروفات تُقرأ من جدول المصروفات نفسه فلا تُحسب مرتين.
        var cash = await _db.TreasuryTransactions.AsNoTracking()
            .Where(x => !x.Category.StartsWith("مصروف "))
            .Select(x => new { x.Id, x.OccurredAtUtc, x.Direction, x.Amount, x.Category, x.Description, x.UserId })
            .ToListAsync(ct);
        var transfers = new HashSet<string> { "تحويل بين الخزائن", "تحصيل من موظف", "تحصيل موظف", "تصفية رحلة" };
        var rows = new List<FinLogRow>();
        foreach (var x in cash)
        {
            var isTransfer = transfers.Contains(x.Category);
            rows.Add(new FinLogRow(x.Id, "cash", x.OccurredAtUtc,
                isTransfer ? "تحويل داخلي" : "خزينة", x.Category,
                isTransfer ? "تحويل" : (x.Direction == LedgerDirection.In ? "وارد" : "منصرف"),
                x.Amount, roleOf.TryGetValue(x.UserId, out var r1) ? r1 : "—", x.Description));
        }
        var expenses = await _db.Expenses.AsNoTracking()
            .Select(x => new { x.Id, x.OccurredAtUtc, x.Amount, x.Category, x.Note, x.UserId })
            .ToListAsync(ct);
        foreach (var x in expenses)
        {
            rows.Add(new FinLogRow(x.Id, "exp", x.OccurredAtUtc, "مصروف", x.Category, "منصرف",
                x.Amount, roleOf.TryGetValue(x.UserId, out var r2) ? r2 : "—", x.Note ?? ""));
        }
        return rows;
    }
}
