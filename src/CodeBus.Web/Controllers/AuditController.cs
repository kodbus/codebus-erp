using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
public class AuditController : Controller
{
    private readonly AuditService _audit;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public AuditController(AuditService audit, CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _audit = audit;
        _db = db;
        _clock = clock;
    }

    private IAppClock _clockOf() => _clock;

    [RequireCapability(Capability.ViewAudit)]
    public async Task<IActionResult> Index(bool failed = false, CancellationToken ct = default)
    {
        ViewData["Failed"] = failed;
        return View(await (failed ? _audit.FailedLoginsAsync(200, ct) : _audit.RecentAsync(400, ct)));
    }

    /// <summary>بند الحماية ٤: سجل الدخولات — كل محاولة بوقتها (القاهرة) وجهازها، بلا حذف ولا تعديل.</summary>
    [RequireCapability(Capability.ViewAudit)]
    public async Task<IActionResult> Logins(bool failed = false, int page = 1, CancellationToken ct = default)
    {
        const int pageSize = 100;
        if (page < 1) page = 1;
        var q = _db.LoginAudits.AsNoTracking().Where(l => !failed || !l.Success);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(l => l.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        ViewData["Failed"] = failed;
        ViewData["Page"] = page;
        ViewData["Pages"] = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        ViewData["Total"] = total;
        return View(rows);
    }

    /// <summary>عدّاد «الجديد» في سجل التدقيق (القديمة: oplog — تصفير عدّاد الجديد).</summary>
    [RequireCapability(Capability.ViewAudit)]
    [HttpGet]
    public async Task<IActionResult> NewCount(string? since, bool failed = false, CancellationToken ct = default)
    {
        var q = _db.AuditLogs.AsNoTracking().AsQueryable();
        if (failed) q = q.Where(l => l.Action == "دخول فاشل");
        DateTime sinceUtc = DateTime.MinValue;
        if (string.IsNullOrWhiteSpace(since))
        {
            // خط الأساس الذي يضبطه زر «تصفير العدّاد» في الإعدادات (قرار المالك ٢٥ ديسمبر).
            var actor = User.ToActor(Machine.Describe(HttpContext));
            sinceUtc = await new ReferenceDataService(_db, new SettingsService(_db), _clockOf()).AuditBaselineAsync(actor.UserId, ct);
        }
        if (!string.IsNullOrWhiteSpace(since) &&
            DateTime.TryParse(since, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var parsed))
            sinceUtc = parsed.Kind == DateTimeKind.Utc ? parsed : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        var count = await q.CountAsync(l => l.OccurredAtUtc > sinceUtc, ct);
        var latest = await q.OrderByDescending(l => l.OccurredAtUtc).Select(l => l.OccurredAtUtc).FirstOrDefaultAsync(ct);
        return Json(new { count, latest = latest == default ? null : latest.ToString("o") });
    }
}
