using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// جدول الورديات والإجازات (البند ٤٨): أسبوع ورديات يُحفظ كوحدة واحدة، وإجازات تُعتمد أو تُرفض بلا حذف.
/// لا يمسّ المال ولا الحضور، ولا يغيّر أي راتب.
/// </summary>
public sealed class ShiftPlanService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly SettingsService _settings;

    public ShiftPlanService(CodeBusDbContext db, IAppClock clock, AuditService audit, SettingsService settings)
    {
        _db = db; _clock = clock; _audit = audit;
        _settings = settings;
    }

    public sealed record Cell(int EmployeeId, string Date, string ShiftType, string? Note);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ShiftPlans (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, EmployeeId INTEGER NOT NULL, Date TEXT NOT NULL,
  ShiftType TEXT NOT NULL DEFAULT 'off', Note TEXT NULL, UpdatedAtUtc TEXT NOT NULL,
  UpdatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE UNIQUE INDEX IF NOT EXISTS IX_ShiftPlans_Emp_Date ON ShiftPlans (EmployeeId, Date);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EmployeeLeaves (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, EmployeeId INTEGER NOT NULL, FromDate TEXT NOT NULL,
  ToDate TEXT NOT NULL, Kind TEXT NOT NULL DEFAULT 'annual', Status TEXT NOT NULL DEFAULT 'pending',
  Note TEXT NULL, DecidedBy TEXT NULL, DecidedAtUtc TEXT NULL, CreatedAtUtc TEXT NOT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
        foreach (var col in new[] { ("FirstApprovedBy", "TEXT NULL"), ("FirstApprovedAtUtc", "TEXT NULL") })
        {
            try
            {
                await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"EmployeeLeaves\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch
            {
                // العمود موجود بالفعل.
            }
        }
    }

    public static string MondayOf(string? date)
    {
        if (!DateTime.TryParseExact((date ?? string.Empty).Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
            return string.Empty;
        var diff = ((int)d.DayOfWeek + 6) % 7; // الاثنين بداية الأسبوع
        return d.AddDays(-diff).ToString("yyyy-MM-dd");
    }

    public async Task<IReadOnlyList<ShiftPlan>> WeekAsync(string? startDate, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var start = MondayOf(startDate);
        if (start.Length == 0) start = MondayOf(Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"));
        var from = start;
        var to = DateTime.ParseExact(start, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            .AddDays(6).ToString("yyyy-MM-dd");
        return await _db.ShiftPlans.AsNoTracking()
            .Where(s => string.Compare(s.Date, from) >= 0 && string.Compare(s.Date, to) <= 0)
            .ToListAsync(ct);
    }

    /// <summary>حفظ خلية واحدة (موظف/يوم). الحفظ يحدّث أو يُنشئ، ولا يترك خلايا مكررة.</summary>
    public async Task<OperationResult<ShiftPlan>> SaveCellAsync(Actor actor, int employeeId, string? date, string? shiftType,
        string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<ShiftPlan>.Fail("جدول الورديات من صلاحية المالك أو المدير.", "forbidden");
        var d = (date ?? string.Empty).Trim();
        if (!DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            return OperationResult<ShiftPlan>.Fail("تاريخ الوردية غير صحيح.", "invalid_date");
        if (!await _db.Employees.AnyAsync(e => e.Id == employeeId, ct))
            return OperationResult<ShiftPlan>.Fail("الموظف غير موجود.", "employee_not_found");
        var t = ShiftPlan.Types.Contains(shiftType) ? shiftType! : "off";

        var cell = await _db.ShiftPlans.FirstOrDefaultAsync(s => s.EmployeeId == employeeId && s.Date == d, ct);
        if (cell is null)
        {
            cell = new ShiftPlan { EmployeeId = employeeId, Date = d };
            _db.ShiftPlans.Add(cell);
        }
        cell.ShiftType = t;
        cell.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        cell.UpdatedAtUtc = _clock.UtcNow;
        cell.UpdatedByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "وردية موظف", "ShiftPlan", cell.Id.ToString(), $"{d} — {ShiftPlan.TypeName(t)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ShiftPlan>.Ok(cell);
    }

    /// <summary>طلب إجازة: يُرفض التداخل مع إجازة معتمدة لنفس الموظف.</summary>
    public async Task<OperationResult<EmployeeLeave>> RequestLeaveAsync(Actor actor, int employeeId, string? from, string? to,
        string? kind, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers) && !Permissions.Has(actor.Role, Capability.ViewTrips))
            return OperationResult<EmployeeLeave>.Fail("طلب الإجازة من صلاحية الموظفين.", "forbidden");
        var f = (from ?? string.Empty).Trim();
        var t = (to ?? string.Empty).Trim();
        if (!DateTime.TryParseExact(f, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var fd) ||
            !DateTime.TryParseExact(t, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var td))
            return OperationResult<EmployeeLeave>.Fail("تاريخ البداية والنهاية مطلوبان بصيغة صحيحة.", "invalid_dates");
        if (td < fd) return OperationResult<EmployeeLeave>.Fail("نهاية الإجازة قبل بدايتها.", "invalid_range");
        if (!await _db.Employees.AnyAsync(e => e.Id == employeeId, ct))
            return OperationResult<EmployeeLeave>.Fail("الموظف غير موجود.", "employee_not_found");

        var overlap = await _db.EmployeeLeaves.AsNoTracking().AnyAsync(l => l.EmployeeId == employeeId
            && l.Status == "approved" && string.Compare(l.FromDate, t) <= 0 && string.Compare(l.ToDate, f) >= 0, ct);
        if (overlap) return OperationResult<EmployeeLeave>.Fail("توجد إجازة معتمدة تتداخل مع هذه الفترة.", "overlap");

        var leave = new EmployeeLeave
        {
            EmployeeId = employeeId,
            FromDate = f,
            ToDate = t,
            Kind = EmployeeLeave.Kinds.Contains(kind) ? kind! : "annual",
            Status = "pending",
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId
        };
        _db.EmployeeLeaves.Add(leave);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب إجازة", "EmployeeLeave", leave.Id.ToString(), $"{f} → {t} — {EmployeeLeave.KindName(leave.Kind)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeLeave>.Ok(leave);
    }

    /// <summary>اعتماد أو رفض: تغيير حالة فقط، والطلب يبقى في السجل.</summary>
    public async Task<OperationResult<EmployeeLeave>> DecideLeaveAsync(Actor actor, int id, bool approve, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<EmployeeLeave>.Fail("اعتماد الإجازات من صلاحية المالك أو المدير.", "forbidden");
        var leave = await _db.EmployeeLeaves.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (leave is null) return OperationResult<EmployeeLeave>.Fail("الطلب غير موجود.", "not_found");
        if (leave.Status == "approved" || leave.Status == "rejected")
            return OperationResult<EmployeeLeave>.Fail("تم البتّ في هذا الطلب بالفعل.", "already_decided");

        // سلسلة الموافقات (البند ٥٠): خطوة واحدة للمالك، أو خطوتان (مدير ثم مالك).
        var steps = int.TryParse(await _settings.GetAsync(SettingsService.HrLeaveApprovalSteps, "1", ct), out var st) ? st : 1;
        if (!approve)
        {
            leave.Status = "rejected";
            leave.DecidedBy = actor.UserName;
            leave.DecidedAtUtc = _clock.UtcNow;
        }
        else if (steps >= 2 && leave.Status == "pending")
        {
            leave.Status = "pending_owner";
            leave.FirstApprovedBy = actor.UserName;
            leave.FirstApprovedAtUtc = _clock.UtcNow;
        }
        else
        {
            leave.Status = "approved";
            leave.DecidedBy = actor.UserName;
            leave.DecidedAtUtc = _clock.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, approve ? "اعتماد إجازة" : "رفض إجازة", "EmployeeLeave", id.ToString(),
            $"{leave.FromDate} → {leave.ToDate}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeLeave>.Ok(leave);
    }

    public async Task<IReadOnlyList<EmployeeLeave>> LeavesAsync(int take = 100, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.EmployeeLeaves.AsNoTracking().OrderByDescending(l => l.Id).Take(take).ToListAsync(ct);
    }
}
