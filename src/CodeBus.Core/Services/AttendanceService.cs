using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الحضور والانصراف: تسجيل بحضور مرة واحدة في اليوم، وحساب التأخير والانصراف المبكر
/// والخصم من الراتب، وكشف حساب الموظف (حضور + تحصيل + خصم + صافي).
/// </summary>
public sealed class AttendanceService
{
    public const string DefaultStart = "09:00";
    public const string DefaultEnd = "01:00";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AttendanceService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Attendance (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  EmployeeId INTEGER NOT NULL,
  OfficeId INTEGER NOT NULL,
  Date TEXT NOT NULL,
  CheckInAtUtc TEXT NULL,
  CheckOutAtUtc TEXT NULL,
  LateMinutes INTEGER NOT NULL DEFAULT 0,
  EarlyMinutes INTEGER NOT NULL DEFAULT 0,
  Deduction TEXT NOT NULL DEFAULT '0',
  Source TEXT NOT NULL DEFAULT 'manual',
  Note TEXT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  IsVoid INTEGER NOT NULL DEFAULT 0,
  VoidReason TEXT NULL);", ct);

        foreach (var sql in new[]
                 {
                     "ALTER TABLE Employees ADD COLUMN StartTime TEXT NULL;",
                     "ALTER TABLE Employees ADD COLUMN EndTime TEXT NULL;",
                     "ALTER TABLE Employees ADD COLUMN QrToken TEXT NULL;"
                 })
        {
            try { await _db.Database.ExecuteSqlRawAsync(sql, ct); } catch { /* العمود موجود */ }
        }
    }

    public static string Today() => Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd");

    private static TimeSpan ParseTime(string? raw, string fallback)
    {
        var t = (raw ?? string.Empty).Trim();
        if (t.Length == 4 && int.TryParse(t, out _)) t = t[..2] + ":" + t[2..];
        return TimeSpan.TryParse(t, out var value) ? value : TimeSpan.Parse(fallback);
    }

    private async Task<(string Start, string End, string? Qr)> ScheduleAsync(int employeeId, CancellationToken ct)
    {
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT StartTime, EndTime, QrToken FROM Employees WHERE Id = @id";
        var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = employeeId; cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return (DefaultStart, DefaultEnd, null);
        return (r.IsDBNull(0) ? DefaultStart : r.GetString(0),
                r.IsDBNull(1) ? DefaultEnd : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2));
    }

    /// <summary>رمز QR ثابت لكل موظف، يُنشأ عند أول طلب.</summary>
    public async Task<string> QrTokenAsync(int employeeId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var (_, _, token) = await ScheduleAsync(employeeId, ct);
        if (!string.IsNullOrWhiteSpace(token)) return token!;
        var fresh = "E" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();
        await _db.Database.ExecuteSqlRawAsync(
            $"UPDATE Employees SET QrToken = '{fresh}' WHERE Id = {employeeId}", ct);
        return fresh;
    }

    public async Task<Employee?> FindByQrAsync(string token, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var t = (token ?? string.Empty).Trim();
        if (t.Length == 0) return null;
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Data.SqlDialect.Apply("SELECT Id FROM Employees WHERE QrToken = @t AND IsActive = 1 LIMIT 1", _db.Database.IsSqlServer());
        var p = cmd.CreateParameter(); p.ParameterName = "@t"; p.Value = t; cmd.Parameters.Add(p);
        var id = await cmd.ExecuteScalarAsync(ct);
        if (id is null || id is DBNull) return null;
        var empId = Convert.ToInt32(id);
        return await _db.Employees.FirstOrDefaultAsync(e => e.Id == empId, ct);
    }

    /// <summary>تسجيل الحضور: مرة واحدة في اليوم، ويُحسب التأخير عن بداية الدوام.</summary>
    public async Task<OperationResult<AttendanceRecord>> CheckInAsync(
        Actor actor, int employeeId, string source = "manual", string? note = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ViewTrips))
            return OperationResult<AttendanceRecord>.Fail("تسجيل الحضور من صلاحية المشرف أو أعلى.", "forbidden");

        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<AttendanceRecord>.Fail("الموظف غير موجود.", "employee_not_found");
        if (!emp.IsActive) return OperationResult<AttendanceRecord>.Fail("الموظف موقوف.", "employee_inactive");

        var officeId = emp.OfficeId ?? actor.OfficeId ?? 0;
        if (officeId == 0) return OperationResult<AttendanceRecord>.Fail("الموظف غير مرتبط بمكتب.", "no_office");
        if (!actor.SeesAllOffices && actor.OfficeId != officeId)
            return OperationResult<AttendanceRecord>.Fail("لا يمكنك تسجيل حضور موظف في مكتب آخر.", "forbidden_office");

        var now = _clock.UtcNow;
        var date = Fmt.ToCairo(now).ToString("yyyy-MM-dd");
        var existing = await _db.AttendanceRecords.FirstOrDefaultAsync(a => a.EmployeeId == employeeId && a.Date == date && !a.IsVoid, ct);
        if (existing is not null)
            return OperationResult<AttendanceRecord>.Fail("حضور هذا الموظف مسجَّل بالفعل اليوم.", "already_checked_in");

        var (startRaw, _, _) = await ScheduleAsync(employeeId, ct);
        var start = ParseTime(startRaw, DefaultStart);
        var local = Fmt.ToCairo(now);
        var late = (int)Math.Max(0, (local.TimeOfDay - start).TotalMinutes);

        var record = new AttendanceRecord
        {
            EmployeeId = employeeId,
            OfficeId = officeId,
            Date = date,
            CheckInAtUtc = now,
            LateMinutes = late,
            Deduction = 0m,
            Source = source,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedByUserId = actor.UserId,
            IsVoid = false
        };
        _db.AttendanceRecords.Add(record);
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "تسجيل حضور", "Attendance", record.Id.ToString(),
            $"{emp.FullName} — {date} — تأخير {late} دقيقة");
        await _db.SaveChangesAsync(ct);
        return OperationResult<AttendanceRecord>.Ok(record);
    }

    /// <summary>تسجيل الانصراف: يحسب الانصراف المبكر والخصم من الراتب.</summary>
    public async Task<OperationResult<AttendanceRecord>> CheckOutAsync(
        Actor actor, int employeeId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var date = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        var record = await _db.AttendanceRecords
            .FirstOrDefaultAsync(a => a.EmployeeId == employeeId && a.Date == date && !a.IsVoid, ct);
        if (record is null) return OperationResult<AttendanceRecord>.Fail("لا يوجد حضور مسجَّل اليوم لهذا الموظف.", "no_check_in");
        if (record.CheckOutAtUtc is not null) return OperationResult<AttendanceRecord>.Fail("الانصراف مسجَّل بالفعل.", "already_checked_out");

        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<AttendanceRecord>.Fail("الموظف غير موجود.", "employee_not_found");
        if (!actor.SeesAllOffices && actor.OfficeId != record.OfficeId)
            return OperationResult<AttendanceRecord>.Fail("لا يمكنك تسجيل انصراف موظف في مكتب آخر.", "forbidden_office");

        var (_, endRaw, _) = await ScheduleAsync(employeeId, ct);
        var end = ParseTime(endRaw, DefaultEnd);
        var local = Fmt.ToCairo(_clock.UtcNow);
        var early = (int)Math.Max(0, (end - local.TimeOfDay).TotalMinutes);

        var rate = emp.Salary <= 0 ? 0m : decimal.Round(emp.Salary / (30m * 8m * 60m), 4);
        var deduction = decimal.Round((record.LateMinutes + early) * rate, 2);

        record.CheckOutAtUtc = _clock.UtcNow;
        record.EarlyMinutes = early;
        record.Deduction = deduction;
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "تسجيل انصراف", "Attendance", record.Id.ToString(),
            $"{emp.FullName} — {date} — مبكر {early} دقيقة — خصم {Fmt.Money(deduction)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<AttendanceRecord>.Ok(record);
    }

    public async Task<OperationResult> VoidAsync(Actor actor, int recordId, string? reason, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers) && !Permissions.Has(actor.Role, Capability.ViewAudit))
            return OperationResult.Fail("إلغاء سجل حضور من صلاحية المشرف أو المالك.", "forbidden");
        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 3) return OperationResult.Fail("سبب الإلغاء مطلوب.", "reason_required");

        var record = await _db.AttendanceRecords.FirstOrDefaultAsync(a => a.Id == recordId, ct);
        if (record is null) return OperationResult.Fail("السجل غير موجود.", "not_found");
        if (record.IsVoid) return OperationResult.Fail("السجل ملغى بالفعل.", "already_void");

        record.IsVoid = true;
        record.VoidReason = why;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء حضور", "Attendance", record.Id.ToString(), $"السبب: {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>تصحيح سجل اليوم: تعديل وقتي الحضور والانصراف وإعادة حساب التأخير والانصراف المبكر (القديمة: attFix).</summary>
    public async Task<OperationResult> UpdateTimesAsync(Actor actor, int employeeId, string date, string? inTime, string? outTime,
        int grace, decimal rate, decimal cap, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ViewTrips))
            return OperationResult.Fail("تصحيح الحضور من صلاحية المشرف أو أعلى.", "forbidden");
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult.Fail("الموظف غير موجود.", "employee_not_found");
        var officeId = emp.OfficeId ?? actor.OfficeId ?? 0;
        if (!actor.SeesAllOffices && actor.OfficeId != officeId)
            return OperationResult.Fail("لا يمكنك تصحيح حضور موظف في مكتب آخر.", "forbidden_office");

        var record = await _db.AttendanceRecords.FirstOrDefaultAsync(a => a.EmployeeId == employeeId && a.Date == date && !a.IsVoid, ct);
        var (startRaw, endRaw, _) = await ScheduleAsync(employeeId, ct);
        var start = ParseTime(startRaw, DefaultStart);
        var end = ParseTime(endRaw, DefaultEnd);

        if (!TryParseLocalTime(date, inTime, out var inUtc) && !string.IsNullOrWhiteSpace(inTime))
            return OperationResult.Fail("وقت الحضور غير صحيح.", "bad_in");
        if (!TryParseLocalTime(date, outTime, out var outUtc) && !string.IsNullOrWhiteSpace(outTime))
            return OperationResult.Fail("وقت الانصراف غير صحيح.", "bad_out");

        if (record is null)
        {
            record = new AttendanceRecord { EmployeeId = employeeId, OfficeId = officeId, Date = date, Source = "manual", CreatedByUserId = actor.UserId };
            _db.AttendanceRecords.Add(record);
        }
        record.CheckInAtUtc = inUtc;
        record.CheckOutAtUtc = outUtc;
        var inLocal = inUtc is null ? (TimeSpan?)null : Fmt.ToCairo(inUtc.Value).TimeOfDay;
        var outLocal = outUtc is null ? (TimeSpan?)null : Fmt.ToCairo(outUtc.Value).TimeOfDay;
        record.LateMinutes = inLocal is null ? 0 : (int)Math.Max(0, (inLocal.Value - start).TotalMinutes);
        record.EarlyMinutes = outLocal is null ? 0 : (int)Math.Max(0, (end - outLocal.Value).TotalMinutes);
        var chargeable = Math.Max(0, record.LateMinutes - grace) + record.EarlyMinutes;
        var ded = decimal.Round(chargeable * rate, 2);
        if (cap > 0 && ded > cap) ded = cap;
        record.Deduction = ded;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تصحيح حضور", "Attendance", record.Id.ToString(), $"{emp.FullName} — {date} — خصم {Fmt.Money(ded)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>يقرأ وقتًا محليًا (HH:mm) في تاريخ معيّن ويحوّله إلى UTC بتوقيت القاهرة.</summary>
    public static bool TryParseLocalTime(string date, string? time, out DateTime? utc)
    {
        utc = null;
        if (string.IsNullOrWhiteSpace(time)) return false;
        var raw = time!.Trim();
        if (!TimeSpan.TryParseExact(raw, new[] { @"hh\:mm", @"h\:mm" }, System.Globalization.CultureInfo.InvariantCulture, out var t)) return false;
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) return false;
        utc = Fmt.FromCairo(d.Date + t);
        return true;
    }

    public async Task<IReadOnlyList<AttendanceRecord>> DayAsync(string? date, int? officeId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var d = string.IsNullOrWhiteSpace(date) ? Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd") : date!.Trim();
        var q = _db.AttendanceRecords.AsNoTracking().Include(a => a.Employee).Where(a => a.Date == d);
        if (officeId is not null) q = q.Where(a => a.OfficeId == officeId);
        return await q.OrderBy(a => a.Employee!.FullName).ToListAsync(ct);
    }

    /// <summary>كشف حساب الموظف: حضور وخصومات وتحصيلات وصافي.</summary>
    public async Task<EmployeeStatement> StatementAsync(int employeeId, string fromDate, string toDate, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        var rows = await _db.AttendanceRecords.AsNoTracking()
            .Where(a => a.EmployeeId == employeeId && !a.IsVoid && string.Compare(a.Date, fromDate) >= 0 && string.Compare(a.Date, toDate) <= 0)
            .OrderBy(a => a.Date).ToListAsync(ct);

        var allCollections = await _db.EmployeeCollections.AsNoTracking()
            .Where(c => c.EmployeeId == employeeId)
            .ToListAsync(ct);
        var collections = allCollections
            .Where(c =>
            {
                var d = Fmt.ToCairo(c.OccurredAtUtc).ToString("yyyy-MM-dd");
                return string.CompareOrdinal(d, fromDate) >= 0 && string.CompareOrdinal(d, toDate) <= 0;
            })
            .OrderBy(c => c.OccurredAtUtc)
            .ToList();

        var deductions = rows.Sum(r => r.Deduction);
        var salary = emp?.Salary ?? 0m;
        return new EmployeeStatement(
            employeeId, emp?.FullName ?? "—", emp?.Job ?? "—", fromDate, toDate,
            rows.Count, rows.Sum(r => r.LateMinutes), rows.Sum(r => r.EarlyMinutes), deductions,
            salary, collections.Count, collections.Sum(c => c.Amount),
            salary - deductions, rows, collections);
    }
}

public sealed record EmployeeStatement(
    int EmployeeId, string FullName, string Job, string FromDate, string ToDate,
    int DaysPresent, int LateMinutes, int EarlyMinutes, decimal Deductions,
    decimal Salary, int CollectionsCount, decimal CollectionsTotal, decimal Net,
    IReadOnlyList<AttendanceRecord> Attendance, IReadOnlyList<EmployeeCollection> Collections);
