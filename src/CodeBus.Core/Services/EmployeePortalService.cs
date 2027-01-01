using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// بوابة الموظف الذاتية (أمر المالك ٢٤ ديسمبر): الموظف يرى يومه وطلباته ومرتبه وحضوره ووردياته،
/// ويسجّل حضوره وانصرافه بنفسه. كل شيء يُقرأ من سجلاته هو فقط، ولا يرى بيانات غيره.
/// </summary>
public sealed class EmployeePortalService
{
    private readonly CodeBusDbContext _db;
    private readonly AttendanceService _attendance;
    private readonly IAppClock _clock;

    public EmployeePortalService(CodeBusDbContext db, AttendanceService attendance, IAppClock clock)
    {
        _db = db; _attendance = attendance; _clock = clock;
    }

    public sealed record ShiftDay(string Date, string Weekday, string Start, string End, string? InTime, string? OutTime, int LateMinutes,
        string? Planned = null);

    /// <summary>مناوبتي القادمة (أمر المالك ٢٩ ديسمبر): أول يوم مجدول ليس راحة، بنوعه وموعده.</summary>
    public sealed record NextShift(string Date, string Weekday, string TypeName, string Start, string End, int DaysAway);

    public sealed record PortalData(
        Employee? Employee,
        string Today,
        AttendanceRecord? TodayRecord,
        IReadOnlyList<ShiftDay> Upcoming,
        EmployeeStatement? Statement,
        IReadOnlyList<EmployeeAdvance> Advances,
        decimal Salary,
        decimal Deductions,
        decimal Net,
        int MonthDays,
        int MonthLateMinutes,
        PayrollItem? LastPayrollItem,
        string? LastPayrollPeriod,
        NextShift? Next = null);

    /// <summary>الموظف المرتبط بحساب المستخدم — البوابة تعمل له وحده.</summary>
    public async Task<Employee?> EmployeeOfAsync(int userId, CancellationToken ct = default)
        => await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.UserId == userId, ct);

    public async Task<PortalData> LoadAsync(Actor actor, CancellationToken ct = default)
    {
        var employee = await EmployeeOfAsync(actor.UserId, ct);
        var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        if (employee is null)
            return new PortalData(null, today, null, Array.Empty<ShiftDay>(), null,
                Array.Empty<EmployeeAdvance>(), 0m, 0m, 0m, 0, 0, null, null);

        await _attendance.EnsureTablesAsync(ct);
        var record = await _db.AttendanceRecords.AsNoTracking()
            .FirstOrDefaultAsync(a => a.EmployeeId == employee.Id && a.Date == today && !a.IsVoid, ct);

        var monthStart = today[..7] + "-01";
        var statement = await _attendance.StatementAsync(employee.Id, monthStart, today, ct);

        var advances = await _db.EmployeeAdvances.AsNoTracking()
            .Where(a => a.EmployeeId == employee.Id && a.DeductedInItemId == null)
            .OrderByDescending(a => a.Id).ToListAsync(ct);

        // ورديات الأسبوعين القادمين من جدول الموظف اليومي + ما سُجّل فعلًا.
        var days = new List<ShiftDay>();
        var from = Fmt.ToCairo(_clock.UtcNow).Date;
        var window = await _db.AttendanceRecords.AsNoTracking()
            .Where(a => a.EmployeeId == employee.Id && !a.IsVoid)
            .ToListAsync(ct);
        // البند ٥٢: جدول الورديات الأسبوعي الذي يضبطه المالك يظهر هنا للموظف بنصه (صباحي/مسائي/ليلي/راحة).
        var lastDay = from.AddDays(13).ToString("yyyy-MM-dd");
        var firstDay = from.ToString("yyyy-MM-dd");
        var plans = await _db.ShiftPlans.AsNoTracking()
            .Where(p => p.EmployeeId == employee.Id && string.Compare(p.Date, firstDay) >= 0 && string.Compare(p.Date, lastDay) <= 0)
            .ToListAsync(ct);
        for (var i = 0; i < 14; i++)
        {
            var day = from.AddDays(i);
            var key = day.ToString("yyyy-MM-dd");
            var rec = window.FirstOrDefault(a => a.Date == key);
            days.Add(new ShiftDay(
                key,
                WeekdayAr(day.DayOfWeek),
                string.IsNullOrWhiteSpace(employee.StartTime) ? Fmt.Time12Of(AttendanceService.DefaultStart) : Fmt.Time12Of(employee.StartTime!),
                string.IsNullOrWhiteSpace(employee.EndTime) ? Fmt.Time12Of(AttendanceService.DefaultEnd) : Fmt.Time12Of(employee.EndTime!),
                rec?.CheckInAtUtc is DateTime ci ? Fmt.Time12(ci) : null,
                rec?.CheckOutAtUtc is DateTime co ? Fmt.Time12(co) : null,
                rec?.LateMinutes ?? 0,
                plans.FirstOrDefault(p => p.Date == key) is { } pl ? CodeBus.Core.Domain.ShiftPlan.TypeName(pl.ShiftType) : null));
        }

        // آخر سطر مرتب للموظف (إن وُجد) من تشغيلات المرتبات.
        var item = await _db.PayrollItems.AsNoTracking()
            .Where(i => i.EmployeeId == employee.Id)
            .OrderByDescending(i => i.Id).FirstOrDefaultAsync(ct);
        var period = item is null ? null
            : await _db.PayrollRuns.AsNoTracking().Where(r => r.Id == item.RunId).Select(r => r.Period).FirstOrDefaultAsync(ct);

        // مناوبتي القادمة: أول يوم في الجدول ليس «راحة»، وإلا أول يوم بعد اليوم.
        NextShift? nextShift = null;
        for (var i = 0; i < days.Count; i++)
        {
            var d = days[i];
            if (string.IsNullOrWhiteSpace(d.Planned) || d.Planned == "راحة") continue;
            nextShift = new NextShift(d.Date, d.Weekday, d.Planned!, d.Start, d.End, i);
            break;
        }

        return new PortalData(employee, today, record, days, statement,
            advances, employee.Salary, statement.Deductions, statement.Net,
            statement.DaysPresent, statement.LateMinutes, item, period, nextShift);
    }

    public static string WeekdayAr(DayOfWeek day) => day switch
    {
        DayOfWeek.Saturday => "السبت",
        DayOfWeek.Sunday => "الأحد",
        DayOfWeek.Monday => "الاثنين",
        DayOfWeek.Tuesday => "الثلاثاء",
        DayOfWeek.Wednesday => "الأربعاء",
        DayOfWeek.Thursday => "الخميس",
        _ => "الجمعة"
    };

    /// <summary>تسجيل حضور الموظف لنفسه — لا يملك تسجيل حضور غيره.</summary>
    public async Task<OperationResult<AttendanceRecord>> CheckInAsync(Actor actor, CancellationToken ct = default)
    {
        var employee = await EmployeeOfAsync(actor.UserId, ct);
        if (employee is null) return OperationResult<AttendanceRecord>.Fail("حسابك غير مرتبط بموظف.", "no_employee");
        return await _attendance.CheckInAsync(actor, employee.Id, "self", "تسجيل ذاتي من بوابة الموظف", ct);
    }

    /// <summary>تسجيل انصراف الموظف لنفسه.</summary>
    public async Task<OperationResult<AttendanceRecord>> CheckOutAsync(Actor actor, CancellationToken ct = default)
    {
        var employee = await EmployeeOfAsync(actor.UserId, ct);
        if (employee is null) return OperationResult<AttendanceRecord>.Fail("حسابك غير مرتبط بموظف.", "no_employee");
        return await _attendance.CheckOutAsync(actor, employee.Id, ct);
    }
}
