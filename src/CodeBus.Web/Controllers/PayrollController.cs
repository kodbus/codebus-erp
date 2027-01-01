using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>المرتبات الشهرية: تشغيل، اعتماد وترحيل، وسلف الموظفين.</summary>
[Authorize]
public class PayrollController : Controller
{
    private readonly PayrollService _payroll;
    private readonly CollectionService _collections;
    private readonly OfficeService _offices;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly SettingsService _settings;

    public PayrollController(PayrollService payroll, CollectionService collections, OfficeService offices,
        CodeBus.Core.Data.CodeBusDbContext db, SettingsService settings)
    {
        _db = db;
        _payroll = payroll;
        _collections = collections;
        _offices = offices;
        _settings = settings;
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(string? month, string? q, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        // شاشة القديمة (V.hr): جدول الموظفين مع مرتب الشهر المختار وأربع بطاقات
        // حماية: الشهر القادم من الرابط قد يكون غير صالح (?month=...) — يُرَدّ إلى الشهر الحالي بدل إسقاط الشاشة.
        var period = PayrollService.SafePeriod(month);
        var employees = await _collections.ListEmployeesAsync(effectiveOffice, false, ct);
        var items = await _db.PayrollItems.AsNoTracking()
            .Join(_db.PayrollRuns.AsNoTracking(), i => i.RunId, r => r.Id, (i, r) => new { i, r })
            .Where(x => x.r.Period == period)
            .Select(x => new { x.i.EmployeeId, x.i.Net, x.r.Status })
            .ToListAsync(ct);
        var paidByEmp = items.Where(x => x.Status != "draft").GroupBy(x => x.EmployeeId)
            .ToDictionary(g => g.Key, g => g.Sum(v => v.Net));
        var draftsByEmp = items.Where(x => x.Status == "draft").GroupBy(x => x.EmployeeId)
            .ToDictionary(g => g.Key, g => g.Sum(v => v.Net));
        ViewData["Month"] = period;
        ViewData["MonthName"] = ArabicMonth(period);
        ViewData["Query"] = q ?? string.Empty;
        ViewData["PaidByEmp"] = paidByEmp;
        ViewData["DraftByEmp"] = draftsByEmp;

        ViewData["InsurancePercent"] = await _settings.GetAsync(SettingsService.PayrollInsurancePercent, "0", ct);
        ViewData["LateGrace"] = await _settings.GetAsync(SettingsService.HrLateGraceMinutes, "0", ct);
        ViewData["AbsenceFactor"] = await _settings.GetAsync(SettingsService.HrAbsenceDayFactor, "1", ct);
        ViewData["DeductionCap"] = await _settings.GetAsync(SettingsService.HrDeductionCapPercent, "0", ct);
        ViewData["CommissionPercent"] = await _settings.GetAsync(SettingsService.HrSalesCommissionPercent, "0", ct);
        ViewData["InsuranceCompanyPercent"] = await _settings.GetAsync(SettingsService.PayrollInsuranceCompanyPercent, "0", ct);
        ViewData["WorkDays"] = await _settings.GetAsync(SettingsService.PayrollWorkDays, "26", ct);
        return View(new PayrollViewModel
        {
            AllEmployees = employees,
            PaidByEmployee = paidByEmp,
            DraftByEmployee = draftsByEmp,
            MonthName = ArabicMonth(period),
            PeriodSelected = period,
            Runs = await _payroll.RunsAsync(ct),
            Employees = await _collections.ListEmployeesAsync(effectiveOffice, true, ct),
            OpenAdvances = await _payroll.OpenAdvancesAsync(ct),
            Offices = await _offices.ListAsync(true, ct),
            Period = PayrollService.CurrentPeriod(),
            CanRun = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            CanApprove = Permissions.Has(actor.Role, Capability.ManageUsers),
            Sheet = await new PayrollSheetService(_db, _settings, HttpContext.RequestServices.GetRequiredService<IAppClock>()).BuildAsync(period, effectiveOffice, ct)
        });
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Run(string? period, int? officeId, CancellationToken ct)
    {
        var result = await _payroll.CreateRunAsync(User.ToActor(Machine.Describe(HttpContext)), period, officeId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُنشئت مسودة مرتبات {result.Value!.Period} — صافي {Fmt.Money(result.Value!.TotalNet)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>حفظ نسب المرتبات (القديمة: «حفظ النسب» — نسبة تأمينات الموظف).</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRates(string? period, decimal insurancePercent, decimal insuranceCompanyPercent, int? workDays, CancellationToken ct)
    {
        if (insurancePercent < 0 || insurancePercent > 30)
        {
            TempData["Error"] = "نسبة تأمينات الموظف يجب أن تكون بين 0 و30.";
            return RedirectToAction(nameof(Index), new { month = period });
        }
        if (insuranceCompanyPercent < 0 || insuranceCompanyPercent > 50)
        {
            TempData["Error"] = "نسبة تأمينات الشركة يجب أن تكون بين 0 و50.";
            return RedirectToAction(nameof(Index), new { month = period });
        }
        await _settings.SetAsync(SettingsService.PayrollInsurancePercent,
            insurancePercent.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        await _settings.SetAsync(SettingsService.PayrollInsuranceCompanyPercent,
            insuranceCompanyPercent.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        if (workDays is int wd && wd is >= 1 and <= 31)
            await _settings.SetAsync(SettingsService.PayrollWorkDays, wd.ToString(), ct);
        TempData["Success"] = "حُفظت النسب. أعد إنشاء المسودة لتُحسب بالأرقام الجديدة.";
        return RedirectToAction(nameof(Index), new { month = period });
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, CancellationToken ct)
    {
        var result = await _payroll.ApproveAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"اعتُمد التشغيل وترحّل: صُرف {Fmt.Money(result.Value)} بحركة خزينة وقيد لكل موظف."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteDraft(int id, CancellationToken ct)
    {
        var result = await _payroll.DeleteDraftAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُذفت المسودة." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Advance(int employeeId, decimal amount, string? note, int installments = 1,
        string? startPeriod = null, string? back = null, CancellationToken ct = default)
    {
        var result = await _payroll.AddAdvanceAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId, amount, note, ct,
            installments, null, startPeriod);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجلت سلفة {Fmt.Money(result.Value!.Amount)} على {result.Value!.Installments} قسطًا ({Fmt.Money(result.Value!.MonthlyAmount)} شهريًا) وتُخصم تلقائيًا من كشف المرتبات."
            : result.Error;
        return Redirect(string.IsNullOrWhiteSpace(back) ? Url.Action(nameof(Advances))! : back!);
    }

    /// <summary>
    /// شاشة الخصومات والجزاءات (أمر main ٢٥ ديسمبر): مبلغ وسبب وشهر، تُخصم مرة واحدة في كشف المرتبات
    /// تلقائيًا، وتظهر سطرًا في الكشف ولا تمنع الموظف من راتبه.
    /// </summary>
    public async Task<IActionResult> Deductions(string? period, CancellationToken ct)
    {
        await _payroll.EnsureTablesAsync(ct);   // الجدول موجود قبل القراءة (لا 500 على قاعدة قائمة)
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var employees = await _db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        if (scope is int oid) employees = employees.Where(e => e.OfficeId == oid).ToList();
        var ids = employees.Select(e => e.Id).ToHashSet();
        var rows = await _db.EmployeeDeductions.AsNoTracking().OrderByDescending(d => d.AtUtc).Take(400).ToListAsync(ct);
        if (scope is not null) rows = rows.Where(d => ids.Contains(d.EmployeeId)).ToList();
        ViewData["Employees"] = employees;
        ViewData["Period"] = string.IsNullOrWhiteSpace(period) ? CodeBus.Core.Services.PayrollService.CurrentPeriod() : period;
        return View(rows);
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDeduction(int employeeId, decimal amount, string? reason, string? period,
        string? kind, CancellationToken ct)
    {
        var r = await _payroll.AddDeductionAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId, amount, reason,
            period, kind, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"سُجّل {(r.Value!.Kind == "penalty" ? "الجزاء" : "الخصم")} {Fmt.Money(r.Value!.Amount)} — يُخصم تلقائيًا في كشف {(r.Value!.Period ?? "أول كشف بعد التسجيل")}."
            : r.Error;
        return RedirectToAction(nameof(Deductions));
    }

    /// <summary>
    /// شاشة السلف (أمر المالك ٢٥ ديسمبر): سلفة بمبلغ وأقساط، ورصيد متبقٍّ لكل موظف،
    /// والخصم يجري تلقائيًا في كشف المرتبات ولا يتجاوز الرصيد.
    /// </summary>
    public async Task<IActionResult> Advances(CancellationToken ct)
    {
        await _payroll.EnsureTablesAsync(ct);
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var advances = await _db.EmployeeAdvances.AsNoTracking().OrderByDescending(a => a.GivenAtUtc).Take(300).ToListAsync(ct);
        var employees = await _db.Employees.AsNoTracking().Where(e => e.IsActive)
            .OrderBy(e => e.FullName).ToListAsync(ct);
        if (scope is int oid) employees = employees.Where(e => e.OfficeId == oid).ToList();
        var empIds = employees.Select(e => e.Id).ToHashSet();
        var rows = advances.Where(a => empIds.Contains(a.EmployeeId) || scope is null).ToList();
        ViewData["Employees"] = employees;
        ViewData["Period"] = CodeBus.Core.Services.PayrollService.CurrentPeriod();
        ViewData["RemainingByEmployee"] = rows
            .GroupBy(a => a.EmployeeId)
            .ToDictionary(g => g.Key, g => g.Sum(a => CodeBus.Core.Services.PayrollService.RemainingOf(a)));
        return View(rows);
    }

    private static string ArabicMonth(string period)
    {
        var names = new[] { "يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };
        if (period.Length >= 7 && int.TryParse(period.Substring(5, 2), out var m) && m >= 1 && m <= 12)
            return names[m - 1] + " " + period.Substring(0, 4);
        return period;
    }

    /// <summary>«＋ موظف» — إضافة موظف من نفس شاشة المرتبات (القديمة: empForm).</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddEmployee(string fullName, string? job, string? phone, decimal salary, decimal allowances, string? month, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _collections.AddEmployeeAsync(actor, fullName, job, actor.SeesAllOffices ? null : actor.OfficeId, salary, phone, null, null, allowances, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُضيف الموظف {result.Value!.FullName} بمرتب {Fmt.Money(result.Value!.Salary)}."
            : result.Error;
        return RedirectToAction(nameof(Index), new { month });
    }

    /// <summary>بدلات الموظف الشهرية — عمود «البدلات» في جدول المرتبات.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAllowances(int employeeId, decimal allowances, string? month, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
        {
            TempData["Error"] = "تعديل البدلات من صلاحية المالك أو المدير.";
            return RedirectToAction(nameof(Index), new { month });
        }
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) { TempData["Error"] = "الموظف غير موجود."; return RedirectToAction(nameof(Index), new { month }); }
        if (allowances < 0) { TempData["Error"] = "البدلات لا تكون سالبة."; return RedirectToAction(nameof(Index), new { month }); }
        var before = emp.Allowances;
        emp.Allowances = decimal.Round(allowances, 2);
        await _db.SaveChangesAsync(ct);
        new AuditService(_db, HttpContext.RequestServices.GetRequiredService<IAppClock>()).Log(actor, "تعديل بدلات", "Employee", emp.Id.ToString(),
            $"{emp.FullName}: البدلات من {Fmt.Money(before)} إلى {Fmt.Money(emp.Allowances)}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = $"حُفظت بدلات {emp.FullName}: {Fmt.Money(emp.Allowances)}.";
        return RedirectToAction(nameof(Index), new { month });
    }

    /// <summary>أيام العمل المتوقعة في الشهر (تُستخدم لحساب الغياب).</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveWorkDays(int workDays, string? month, CancellationToken ct)
    {
        if (workDays is < 1 or > 31) { TempData["Error"] = "أيام العمل بين ١ و٣١."; return RedirectToAction(nameof(Index), new { month }); }
        await _settings.SetAsync(SettingsService.PayrollWorkDays, workDays.ToString(), ct);
        TempData["Success"] = $"أيام العمل المتوقعة في الشهر: {workDays} يومًا.";
        return RedirectToAction(nameof(Index), new { month });
    }

    /// <summary>كشف التأمينات الشهري لكل موظف: الأساسي وحصة الموظف وحصة الشركة والإجمالي.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Insurance(string? month, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var period = PayrollService.SafePeriod(month);
        var rows = await _payroll.InsuranceStatementAsync(period, effectiveOffice, ct);
        ViewData["Month"] = period;
        ViewData["MonthName"] = ArabicMonth(period);
        ViewData["EmployeePercent"] = await _settings.GetAsync(SettingsService.PayrollInsurancePercent, "0", ct);
        ViewData["CompanyPercent"] = await _settings.GetAsync(SettingsService.PayrollInsuranceCompanyPercent, "0", ct);
        return View(rows);
    }

    /// <summary>البند ٤٩: قواعد الجزاءات — سماح التأخير، معامل يوم الغياب، وسقف إجمالي الخصم.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePenaltyRules(int lateGraceMinutes, decimal absenceDayFactor, decimal deductionCapPercent,
        decimal salesCommissionPercent, string? month, CancellationToken ct)
    {
        if (lateGraceMinutes < 0 || lateGraceMinutes > 600) lateGraceMinutes = 0;
        if (absenceDayFactor < 0 || absenceDayFactor > 3) absenceDayFactor = 1m;
        if (deductionCapPercent < 0 || deductionCapPercent > 100) deductionCapPercent = 0m;
        await _settings.SetAsync(SettingsService.HrLateGraceMinutes, lateGraceMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        await _settings.SetAsync(SettingsService.HrAbsenceDayFactor, absenceDayFactor.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        await _settings.SetAsync(SettingsService.HrDeductionCapPercent, deductionCapPercent.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        if (salesCommissionPercent < 0 || salesCommissionPercent > 100) salesCommissionPercent = 0m;
        await _settings.SetAsync(SettingsService.HrSalesCommissionPercent, salesCommissionPercent.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        TempData["Success"] = "حُفظت قواعد الجزاءات.";
        return RedirectToAction(nameof(Index), new { month });
    }
}
