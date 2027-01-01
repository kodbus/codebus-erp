using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>ملف الموظف وجدول عمله — يُفتحان من شاشة المرتبات (القديمة: empForm و empSchedForm).</summary>
[Authorize]
public class EmployeesController : Controller
{
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly PayrollService _payroll;
    private readonly IAppClock _clock;

    public EmployeesController(CodeBus.Core.Data.CodeBusDbContext db, PayrollService payroll, IAppClock clock)
    {
        _db = db; _payroll = payroll; _clock = clock;
    }

    /// <summary>شاشة «الموظفون» — كما في القديمة (hr): إضافة، تعديل، إيقاف/تشغيل، ربط الحساب، الراتب، الوظيفة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(string? q, CancellationToken ct)
    {
        var term = (q ?? string.Empty).Trim();
        var list = await _db.Employees.AsNoTracking().Include(x => x.Office).OrderBy(x => x.FullName).ToListAsync(ct);
        if (term.Length > 0)
            list = list.Where(e => e.FullName.Contains(term, StringComparison.OrdinalIgnoreCase)
                                || (e.Job ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        var users = await _db.Users.AsNoTracking().OrderBy(x => x.FullName).ToListAsync(ct);
        ViewData["Users"] = users;
        ViewData["Q"] = term;
        ViewData["Offices"] = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        return View(list);
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string fullName, string? job, string? phone, decimal salary, int? officeId, int? userId, bool isActive, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fullName) || fullName.Trim().Length < 3)
        {
            TempData["Error"] = "اسم الموظف مطلوب (٣ أحرف على الأقل).";
            return RedirectToAction(nameof(Index));
        }
        var e = new Employee
        {
            FullName = fullName.Trim(),
            Job = string.IsNullOrWhiteSpace(job) ? "موظف حجز" : job!.Trim(),
            Phone = phone?.Trim(),
            Salary = salary < 0 ? 0 : salary,
            OfficeId = officeId,
            UserId = userId,
            IsActive = isActive,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.Employees.Add(e);
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "أُضيف الموظف: " + e.FullName;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, CancellationToken ct)
    {
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        e.IsActive = !e.IsActive;
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = (e.IsActive ? "أُعيد تشغيل: " : "أُوقف: ") + e.FullName;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>ربط الموظف بحساب مستخدم — يُحفظ على ملف الموظف.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Link(int id, int? userId, CancellationToken ct)
    {
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        e.UserId = userId;
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = userId is null ? "أُلغي ربط الحساب." : "رُبط الحساب بالموظف.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>بحث الحسابات لخانة «ربط الحساب» — يُنادى عند الكتابة فقط، فلا تُبنى ٤٧٠ خيارًا في كل صفحة.</summary>
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> UserSearch(string? q, CancellationToken ct)
    {
        var term = (q ?? string.Empty).Trim();
        var query = _db.Users.AsNoTracking().AsQueryable();
        if (term.Length > 0)
            query = query.Where(u => u.FullName.Contains(term) || u.UserName.Contains(term));
        var rows = await query.OrderBy(u => u.FullName).Take(20)
            .Select(u => new { id = u.Id, name = (u.FullName == null || u.FullName == "") ? (u.UserName ?? "") : u.FullName, userName = u.UserName })
            .ToListAsync(ct);
        return Json(rows);
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> File(int id, CancellationToken ct)
    {
        var e = await _db.Employees.AsNoTracking().Include(x => x.Office).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        var items = await _db.PayrollItems.AsNoTracking()
            .Join(_db.PayrollRuns.AsNoTracking(), i => i.RunId, r => r.Id, (i, r) => new { i, r })
            .Where(x => x.i.EmployeeId == id)
            .OrderByDescending(x => x.r.Period)
            .Select(x => new EmployeePayRow { Period = x.r.Period, Base = x.i.BaseSalary, Deductions = x.i.Deductions, Advances = x.i.Advances, Net = x.i.Net, Status = x.r.Status })
            .ToListAsync(ct);
        ViewBag.Payroll = items;
        return View(e);
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, string fullName, string? job, string? phone, decimal salary, bool isActive, CancellationToken ct)
    {
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (string.IsNullOrWhiteSpace(fullName) || fullName.Trim().Length < 3)
        {
            TempData["Error"] = "اسم الموظف مطلوب (٣ أحرف على الأقل).";
            return RedirectToAction(nameof(File), new { id });
        }
        e.FullName = fullName.Trim();
        e.Job = string.IsNullOrWhiteSpace(job) ? e.Job : job!.Trim();
        e.Phone = phone?.Trim();
        e.Salary = salary;
        e.IsActive = isActive;
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "حُفظ ملف الموظف.";
        return RedirectToAction(nameof(File), new { id });
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Schedule(int id, CancellationToken ct)
    {
        var e = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        // رمز الحضور مخفي عن الجميع، والمالك وحده يرى قيمته (هو من يعطيه للموظف).
        ViewData["CanSeePin"] = User.IsInRole(nameof(Role.Owner)) || User.ToActor(Machine.Describe(HttpContext)).Role == Role.Owner;
        return View(e);
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSchedule(int id, string? startTime, string? endTime, string? pin, CancellationToken ct)
    {
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        e.StartTime = string.IsNullOrWhiteSpace(startTime) ? null : startTime;
        e.EndTime = string.IsNullOrWhiteSpace(endTime) ? null : endTime;
        // الحقل مخفي عن غير المالك: لا يُمسح الرمز إذا وصل الحقل فارغًا.
        if (!string.IsNullOrWhiteSpace(pin)) e.Pin = pin!.Trim();
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "حُفظ جدول العمل.";
        return RedirectToAction(nameof(Schedule), new { id });
    }
}

public sealed class EmployeePayRow
{
    public string Period { get; init; } = string.Empty;
    public decimal Base { get; init; }
    public decimal Deductions { get; init; }
    public decimal Advances { get; init; }
    public decimal Net { get; init; }
    public string Status { get; init; } = string.Empty;
}
