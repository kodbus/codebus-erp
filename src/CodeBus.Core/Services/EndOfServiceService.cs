using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٥٧: تسوية نهاية الخدمة. الحساب صريح أمام المالك:
/// أجر اليوم = الراتب ÷ ٣٠ · أجر الإجازات = أجر اليوم × الأيام المتبقية ·
/// المكافأة = سنوات الخدمة × أيام المكافأة عن السنة × أجر اليوم (أو مبلغ يدخله المالك) ·
/// الصافي = الإجازات + المكافأة + مستحقات أخرى − خصومات.
/// لا تُصرف التسوية إلا بعد الاعتماد، والصرف حركة خزينة بقيد تلقائي على حساب الأجور 5050.
/// </summary>
public sealed class EndOfServiceService
{
    public static readonly string[] Reasons = { "استقالة", "انتهاء عقد", "إحالة للمعاش", "فصل", "وفاة", "أخرى" };

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly AccountingService _accounting;

    public EndOfServiceService(CodeBusDbContext db, IAppClock clock, AuditService audit, AccountingService accounting)
    {
        _db = db; _clock = clock; _audit = audit; _accounting = accounting;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EndOfServices (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, EmployeeId INTEGER NOT NULL, EmployeeName TEXT NOT NULL,
  HireDate TEXT NOT NULL, LastWorkingDate TEXT NOT NULL, Reason TEXT NOT NULL,
  YearsOfService TEXT NOT NULL, MonthlySalary TEXT NOT NULL, DailySalary TEXT NOT NULL,
  LeaveDays TEXT NOT NULL, LeavePay TEXT NOT NULL, GratuityDaysPerYear TEXT NOT NULL,
  GratuityAmount TEXT NOT NULL, OtherDues TEXT NOT NULL, Deductions TEXT NOT NULL, NetDues TEXT NOT NULL,
  Note TEXT NULL, Status TEXT NOT NULL, TreasuryTransactionId INTEGER NULL, JournalEntryId INTEGER NULL,
  CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0, ApprovedAtUtc TEXT NULL,
  ApprovedByUserId INTEGER NULL);", ct);
        try
        {
            await _db.Database.ExecuteSqlRawAsync("ALTER TABLE Employees ADD COLUMN HireDate TEXT NULL;", ct);
        }
        catch
        {
            // العمود موجود بالفعل.
        }
    }

    /// <summary>حساب التسوية كما ستُحفظ (يُستدعى من الشاشة للمعاينة ومن الحفظ).</summary>
    public static (decimal Years, decimal Daily, decimal LeavePay, decimal Gratuity, decimal Net) Compute(
        decimal salary, DateTime hireDate, DateTime lastWorkingDate, decimal leaveDays,
        decimal gratuityDaysPerYear, decimal? gratuityOverride, decimal otherDues, decimal deductions)
    {
        var daily = decimal.Round(salary / 30m, 2);
        var days = (lastWorkingDate.Date - hireDate.Date).TotalDays;
        var years = decimal.Round((decimal)Math.Max(0, days) / 365.25m, 2);
        var leavePay = decimal.Round(daily * Math.Max(0m, leaveDays), 2);
        var gratuity = gratuityOverride is decimal g && g >= 0
            ? decimal.Round(g, 2)
            : decimal.Round(years * Math.Max(0m, gratuityDaysPerYear) * daily, 2);
        var net = decimal.Round(leavePay + gratuity + Math.Max(0m, otherDues) - Math.Max(0m, deductions), 2);
        return (years, daily, leavePay, gratuity, net);
    }

    public async Task<IReadOnlyList<EndOfService>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.EndOfServices.AsNoTracking().OrderBy(e => e.Status == "معتمد").ThenByDescending(e => e.Id).ToListAsync(ct);
    }

    public async Task<OperationResult<EndOfService>> SaveDraftAsync(Actor actor, int id, int employeeId,
        string? hireDate, string? lastWorkingDate, string? reason, decimal leaveDays, decimal gratuityDaysPerYear,
        decimal? gratuityOverride, decimal otherDues, decimal deductions, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<EndOfService>.Fail("تسوية نهاية الخدمة من صلاحية المالك أو المدير.", "forbidden");

        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<EndOfService>.Fail("الموظف غير موجود.", "employee_not_found");

        if (!TryDate(hireDate, out var hire) || !TryDate(lastWorkingDate, out var last))
            return OperationResult<EndOfService>.Fail("تاريخ التعيين وتاريخ آخر يوم عمل مطلوبان.", "invalid_dates");
        if (last.Date < hire.Date)
            return OperationResult<EndOfService>.Fail("آخر يوم عمل قبل تاريخ التعيين.", "dates_reversed");
        if (leaveDays < 0 || otherDues < 0 || deductions < 0 || gratuityDaysPerYear < 0)
            return OperationResult<EndOfService>.Fail("لا تُقبل قيم سالبة.", "negative");

        var r = reason is not null && Reasons.Contains(reason.Trim()) ? reason.Trim() : "أخرى";
        var (years, daily, leavePay, gratuity, net) = Compute(emp.Salary, hire, last, leaveDays,
            gratuityDaysPerYear, gratuityOverride, otherDues, deductions);
        if (net < 0) return OperationResult<EndOfService>.Fail("الصافي سالب: الخصومات أكبر من المستحقات.", "negative_net");

        EndOfService? e0 = id > 0 ? await _db.EndOfServices.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        if (id > 0 && e0 is null) return OperationResult<EndOfService>.Fail("التسوية غير موجودة.", "not_found");
        if (e0 is not null && e0.Status == "معتمد")
            return OperationResult<EndOfService>.Fail("التسوية معتمدة ومصروفة — لا تُعدَّل.", "already_approved");
        if (e0 is null)
        {
            e0 = new EndOfService { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.EndOfServices.Add(e0);
        }
        e0.EmployeeId = emp.Id;
        e0.EmployeeName = emp.FullName;
        e0.HireDate = hire.Date;
        e0.LastWorkingDate = last.Date;
        e0.Reason = r;
        e0.YearsOfService = years;
        e0.MonthlySalary = emp.Salary;
        e0.DailySalary = daily;
        e0.LeaveDays = leaveDays;
        e0.LeavePay = leavePay;
        e0.GratuityDaysPerYear = gratuityDaysPerYear;
        e0.GratuityAmount = gratuity;
        e0.OtherDues = decimal.Round(otherDues, 2);
        e0.Deductions = decimal.Round(deductions, 2);
        e0.NetDues = net;
        e0.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        e0.Status = "مسودة";

        // تاريخ التعيين يُثبت على ملف الموظف إن كان فارغًا (لا يُغيَّر تاريخ قائم بلا أمر).
        if (emp.HireDate is null) emp.HireDate = hire.Date;

        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل تسوية نهاية خدمة" : "تسوية نهاية خدمة", "EndOfService", e0.Id.ToString(),
            $"{emp.FullName} — {r} — صافي {Fmt.Money(net)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EndOfService>.Ok(e0);
    }

    /// <summary>اعتماد التسوية وصرفها من خزينة مكتب الموظف بحركة خزينة وقيد تلقائي على 5050.</summary>
    public async Task<OperationResult<decimal>> ApproveAsync(Actor actor, int id, bool stopEmployee, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<decimal>.Fail("اعتماد نهاية الخدمة من صلاحية المالك أو المدير.", "forbidden");

        var e0 = await _db.EndOfServices.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e0 is null) return OperationResult<decimal>.Fail("التسوية غير موجودة.", "not_found");
        if (e0.Status == "معتمد") return OperationResult<decimal>.Fail("التسوية معتمدة بالفعل.", "already_approved");
        if (await _accounting.IsLockedAsync(Fmt.FromCairo(e0.LastWorkingDate.Date), ct))
            return OperationResult<decimal>.Fail("الفترة المحاسبية مقفولة. افتحها أولًا.", "period_locked");

        var emp = await _db.Employees.FirstOrDefaultAsync(x => x.Id == e0.EmployeeId, ct);
        var officeId = emp?.OfficeId ?? actor.OfficeId;

        if (e0.NetDues > 0)
        {
            var movement = new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = LedgerDirection.Out,
                Amount = e0.NetDues,
                Category = "أجور نهاية خدمة",
                Description = $"نهاية خدمة — {e0.EmployeeName} ({e0.Reason})",
                UserId = actor.UserId,
                ReferenceNumber = $"EOS-{e0.Id}",
                OfficeId = officeId
            };
            _db.TreasuryTransactions.Add(movement);
            await _db.SaveChangesAsync(ct);
            var posted = await _db.JournalEntries.AsNoTracking()
                .FirstOrDefaultAsync(j => j.SourceType == TreasuryPostingService.SourceType && j.SourceId == movement.Id.ToString(), ct);
            e0.TreasuryTransactionId = movement.Id;
            e0.JournalEntryId = posted?.Id;
        }

        e0.Status = "معتمد";
        e0.ApprovedAtUtc = _clock.UtcNow;
        e0.ApprovedByUserId = actor.UserId;
        if (stopEmployee && emp is not null) emp.IsActive = false;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "اعتماد نهاية خدمة", "EndOfService", e0.Id.ToString(),
            $"{e0.EmployeeName} — صافي {Fmt.Money(e0.NetDues)}{(stopEmployee ? " — وأُوقف الموظف" : "")}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(e0.NetDues);
    }

    private static bool TryDate(string? s, out DateTime d) =>
        DateTime.TryParseExact((s ?? string.Empty).Trim(), "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d);
}
