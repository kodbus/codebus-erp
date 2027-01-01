using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// جدول المرتبات كما في النسخة القديمة: الأساسي · البدلات · غياب (يوم) · تأخير (د) · خصم · تأمينات · سلف · الصافي،
/// بسطر إجمالي. كل الأرقام مشتقة: الغياب = أيام العمل المتوقعة − أيام الحضور المسجّلة، والتأخير = دقائق التأخير
/// والانصراف المبكر، والخصم بقاعدة الخصم القائمة نفسها (قيمة اليوم = الأساسي ÷ ٣٠، وقيمة الدقيقة = ذلك ÷ ٤٨٠).
/// </summary>
public sealed class PayrollSheetService
{
    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _now;

    public PayrollSheetService(CodeBusDbContext db, SettingsService settings, IAppClock? clock = null)
    {
        _db = db; _settings = settings;
        _now = clock ?? new SystemClock();
    }

    public const decimal DaysPerMonth = 30m;
    public const decimal HoursPerDay = 8m;

    public sealed record Row(int EmployeeId, string Name, string Job, string? Phone, bool IsActive,
        decimal Basic, decimal Allowances, int AbsenceDays, int LateMinutes, decimal AbsenceDeduction,
        decimal LateDeduction, decimal Deduction, decimal Insurance, decimal Advances, decimal Net,
        decimal Commission = 0m, decimal Bonuses = 0m);

    public sealed record Sheet(string Period, int WorkDays, decimal InsurancePercent, IReadOnlyList<Row> Rows)
    {
        /// <summary>الأيام المتوقعة حتى تاريخ اليوم داخل الشهر (أساس حساب الغياب).</summary>
        public int ExpectedDays { get; init; }

        public decimal TotalBasic => Rows.Sum(r => r.Basic);
        public decimal TotalAllowances => Rows.Sum(r => r.Allowances);
        public int TotalAbsenceDays => Rows.Sum(r => r.AbsenceDays);
        public int TotalLateMinutes => Rows.Sum(r => r.LateMinutes);
        public decimal TotalDeduction => Rows.Sum(r => r.Deduction);
        public decimal TotalInsurance => Rows.Sum(r => r.Insurance);
        public decimal TotalAdvances => Rows.Sum(r => r.Advances);
        public decimal TotalNet => Rows.Sum(r => r.Net);
    }

    public static (DateTime From, DateTime To) Range(string period)
    {
        var start = DateTime.ParseExact(period + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return (start, start.AddMonths(1));
    }

    public static decimal DayValue(decimal basic) => basic <= 0 ? 0m : decimal.Round(basic / DaysPerMonth, 4);
    public static decimal MinuteValue(decimal basic) => basic <= 0 ? 0m : decimal.Round(basic / (DaysPerMonth * HoursPerDay * 60m), 4);

    public async Task<Sheet> BuildAsync(string? period, int? officeId, CancellationToken ct = default)
    {
        var p = string.IsNullOrWhiteSpace(period) ? PayrollService.CurrentPeriod() : period!.Trim();
        var (from, to) = Range(p);
        var fromStr = from.ToString("yyyy-MM-dd");
        var toStr = to.AddDays(-1).ToString("yyyy-MM-dd");

        var workDays = int.TryParse(await _settings.GetAsync(SettingsService.PayrollWorkDays, "26", ct), out var wd) && wd is > 0 and <= 31
            ? wd : 26;
        var insPct = decimal.TryParse(await _settings.GetAsync(SettingsService.PayrollInsurancePercent, "0", ct),
            System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var ip) ? ip : 0m;

        // البند ٤٩: قواعد الجزاءات — سماح التأخير، معامل يوم الغياب، وسقف إجمالي الخصم.
        static decimal Num(string raw, decimal fallback) =>
            decimal.TryParse(raw, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;
        var graceMinutes = (int)Math.Max(0m, Num(await _settings.GetAsync(SettingsService.HrLateGraceMinutes, "0", ct), 0m));
        var absenceFactor = Num(await _settings.GetAsync(SettingsService.HrAbsenceDayFactor, "1", ct), 1m);
        if (absenceFactor < 0) absenceFactor = 0;
        var capPercent = Num(await _settings.GetAsync(SettingsService.HrDeductionCapPercent, "0", ct), 0m);
        // البند ٥١: عمولة بيع على مبيعات الموظف (تذاكر أصدرها بنفسه في الشهر) — ٠ = بلا عمولة.
        var commissionPercent = Num(await _settings.GetAsync(SettingsService.HrSalesCommissionPercent, "0", ct), 0m);
        if (commissionPercent < 0) commissionPercent = 0;

        var employees = await _db.Employees.AsNoTracking()
            .Where(e => officeId == null || e.OfficeId == officeId)
            .OrderBy(e => e.FullName).ToListAsync(ct);

        var attendance = await _db.AttendanceRecords.AsNoTracking().Where(a => !a.IsVoid).ToListAsync(ct);
        var advances = await _db.EmployeeAdvances.AsNoTracking().Where(a => a.DeductedInItemId == null).ToListAsync(ct);

        // الأيام المتوقعة تُحسب على ما مضى من الشهر فقط: شهر جارٍ لا يُحسب كاملًا قبل انتهائه.
        var todayCairo = Fmt.ToCairo(_now.UtcNow).Date;
        var monthDays = DateTime.DaysInMonth(from.Year, from.Month);
        var elapsed = todayCairo < from.Date ? 0
            : todayCairo >= to.Date ? monthDays
            : (todayCairo - from.Date).Days + 1;
        var expectedDays = elapsed <= 0 ? 0 : (int)Math.Round(workDays * elapsed / (decimal)monthDays, MidpointRounding.AwayFromZero);

        // البند ٥٥: العطلات المسجَّلة في التقويم ليست أيام عمل، فلا تُحسب غيابًا.
        // (الجدول قد لا يكون موجودًا بعد؛ غيابه لا يوقف جدول المرتبات.)
        var holidaysElapsed = 0;
        try
        {
            var cutoff = todayCairo >= to.Date ? to.AddDays(-1) : todayCairo;
            if (cutoff >= from.Date)
                holidaysElapsed = await _db.Holidays.AsNoTracking()
                    .CountAsync(h => h.IsActive && h.Date >= from.Date && h.Date <= cutoff.Date, ct);
        }
        catch
        {
            holidaysElapsed = 0;
        }
        expectedDays = Math.Max(0, expectedDays - holidaysElapsed);

        var rows = new List<Row>();
        foreach (var emp in employees)
        {
            var mine = attendance.Where(a => a.EmployeeId == emp.Id
                && string.CompareOrdinal(a.Date, fromStr) >= 0 && string.CompareOrdinal(a.Date, toStr) <= 0).ToList();
            var presentDays = mine.Select(a => a.Date).Distinct().Count();
            // لا يُحسب غياب لمن لا سجل حضور له في الشهر أصلًا (موظف لم يبدأ تسجيل حضوره بعد)،
            // حتى لا يصير مرتبه صفرًا بسبب غياب مُقدَّر لم يُرصد.
            var absenceDays = presentDays == 0 ? 0 : Math.Max(0, expectedDays - presentDays);
            var lateMinutes = mine.Sum(a => a.LateMinutes + a.EarlyMinutes);

            var basic = emp.Salary;
            var allowances = emp.Allowances;
            var absenceDeduction = decimal.Round(absenceDays * DayValue(basic) * absenceFactor, 2);
            // السماح يُطرح من دقائق التأخير والانصراف المبكر معًا، ولا يصير سالبًا.
            var chargeableLate = Math.Max(0, lateMinutes - graceMinutes);
            var lateDeduction = decimal.Round(chargeableLate * MinuteValue(basic), 2);
            var deduction = decimal.Round(absenceDeduction + lateDeduction, 2);
            if (capPercent > 0 && basic > 0)
            {
                var cap = decimal.Round(basic * capPercent / 100m, 2);
                if (deduction > cap) deduction = cap;
            }
            var insurance = decimal.Round(basic * insPct / 100m, 2);
            var advance = decimal.Round(advances.Where(a => a.EmployeeId == emp.Id && a.GivenAtUtc < Fmt.FromCairo(to)).Sum(a => a.Amount), 2);
            // مبيعات الموظف: التذاكر التي أصدرها في الشهر ولم تُلغَ.
            decimal commission = 0m;
            if (commissionPercent > 0 && emp.UserId is int uid)
            {
                var fromUtc = Fmt.FromCairo(from);
                var toUtc = Fmt.FromCairo(to);
                var soldPrices = await _db.Tickets.AsNoTracking()
                    .Where(t => t.IssuedByUserId == uid && t.Status == TicketStatus.Issued
                        && t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc)
                    .Select(t => t.Price).ToListAsync(ct);
                var sold = soldPrices.Sum();
                commission = decimal.Round(sold * commissionPercent / 100m, 2);
            }
            // البند ٥٨: المكافآت المعتمدة لهذا الشهر التي لم تُصرف بعد تُضاف للصافي.
            decimal bonuses = 0m;
            try
            {
                var pending = await _db.EmployeeBonuses.AsNoTracking()
                    .Where(b => b.EmployeeId == emp.Id && b.Status == "معتمد" && b.WithPayroll
                        && b.PaidInPayrollRunId == null && b.ForMonth == p)
                    .Select(b => b.Amount).ToListAsync(ct);
                bonuses = decimal.Round(pending.Sum(), 2);
            }
            catch
            {
                bonuses = 0m;
            }
            var net = decimal.Round(basic + allowances + commission + bonuses - deduction - insurance - advance, 2);

            rows.Add(new Row(emp.Id, emp.FullName, emp.Job, emp.Phone, emp.IsActive, decimal.Round(basic, 2),
                decimal.Round(allowances, 2), absenceDays, lateMinutes, absenceDeduction, lateDeduction, deduction,
                insurance, advance, net, commission, bonuses));
        }
        return new Sheet(p, workDays, insPct, rows) { ExpectedDays = expectedDays };
    }

    /// <summary>عدّاد الغياب لشاشة الحضور: المتوقع والمتوسط الحضور والغياب في شهر.</summary>
    public async Task<(int WorkDays, int PresentToday, int AbsentToday)> AbsenceCounterAsync(string? date, int? officeId, CancellationToken ct = default)
    {
        var workDays = int.TryParse(await _settings.GetAsync(SettingsService.PayrollWorkDays, "26", ct), out var wd) && wd > 0 ? wd : 26;
        var day = string.IsNullOrWhiteSpace(date) ? Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd") : date!;
        var active = await _db.Employees.AsNoTracking().CountAsync(e => e.IsActive && (officeId == null || e.OfficeId == officeId), ct);
        var present = await _db.AttendanceRecords.AsNoTracking()
            .Where(a => a.Date == day && !a.IsVoid && (officeId == null || a.OfficeId == officeId))
            .Select(a => a.EmployeeId).Distinct().CountAsync(ct);
        return (workDays, present, Math.Max(0, active - present));
    }
}
