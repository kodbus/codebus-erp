using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٥٦: أجهزة البصمة واستيراد بصماتها إلى الحضور.
/// لا يُفترض بروتوكول جهاز معيّن: الجهاز يُسجَّل ببياناته، والبصمات تُستورد نصًّا
/// (اسم الموظف، التاريخ، الحضور، الانصراف) فتُنسب إلى سجل الحضور بمصدر «بصمة».
/// </summary>
public sealed class FingerprintService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public FingerprintService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record DeviceRow(int Id, string Name, string Model, string Serial, string Address,
        string Office, bool IsActive, DateTime? LastImportUtc);

    public sealed record ImportResult(int Added, int Updated, int Skipped, IReadOnlyList<string> Errors);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS FingerprintDevices (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Model TEXT NULL, Serial TEXT NULL,
  IpAddress TEXT NULL, Port INTEGER NULL, OfficeId INTEGER NULL, Note TEXT NULL,
  IsActive INTEGER NOT NULL DEFAULT 1, LastImportUtc TEXT NULL, CreatedAtUtc TEXT NOT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public async Task<IReadOnlyList<DeviceRow>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var rows = await _db.FingerprintDevices.AsNoTracking().Include(d => d.Office)
            .OrderByDescending(d => d.IsActive).ThenBy(d => d.Name).ToListAsync(ct);
        return rows.Select(d => new DeviceRow(d.Id, d.Name, d.Model ?? "—", d.Serial ?? "—",
            string.IsNullOrWhiteSpace(d.IpAddress) ? "—" : (d.Port is > 0 ? $"{d.IpAddress}:{d.Port}" : d.IpAddress!),
            d.Office?.Name ?? "—", d.IsActive, d.LastImportUtc)).ToList();
    }

    public async Task<OperationResult<FingerprintDevice>> SaveAsync(Actor actor, int id, string? name, string? model,
        string? serial, string? ip, int? port, int? officeId, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<FingerprintDevice>.Fail("أجهزة البصمة من صلاحية المالك أو المدير.", "forbidden");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<FingerprintDevice>.Fail("اسم الجهاز مطلوب.", "invalid_name");
        if (officeId is int oid && oid > 0 && !await _db.Offices.AnyAsync(o => o.Id == oid, ct))
            return OperationResult<FingerprintDevice>.Fail("المكتب المختار غير موجود.", "office_not_found");

        FingerprintDevice? dev = id > 0 ? await _db.FingerprintDevices.FirstOrDefaultAsync(d => d.Id == id, ct) : null;
        if (id > 0 && dev is null) return OperationResult<FingerprintDevice>.Fail("الجهاز غير موجود.", "not_found");
        if (dev is null)
        {
            dev = new FingerprintDevice { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.FingerprintDevices.Add(dev);
        }
        dev.Name = n;
        dev.Model = string.IsNullOrWhiteSpace(model) ? null : model!.Trim();
        dev.Serial = string.IsNullOrWhiteSpace(serial) ? null : serial!.Trim();
        dev.IpAddress = string.IsNullOrWhiteSpace(ip) ? null : ip!.Trim();
        dev.Port = port is > 0 and < 65536 ? port : null;
        dev.OfficeId = officeId is > 0 ? officeId : null;
        dev.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل جهاز بصمة" : "جهاز بصمة جديد", "FingerprintDevice", dev.Id.ToString(), n);
        await _db.SaveChangesAsync(ct);
        return OperationResult<FingerprintDevice>.Ok(dev);
    }

    public async Task<OperationResult<FingerprintDevice>> ToggleAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<FingerprintDevice>.Fail("أجهزة البصمة من صلاحية المالك أو المدير.", "forbidden");
        var dev = await _db.FingerprintDevices.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (dev is null) return OperationResult<FingerprintDevice>.Fail("الجهاز غير موجود.", "not_found");
        dev.IsActive = !dev.IsActive;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, dev.IsActive ? "تفعيل جهاز بصمة" : "إيقاف جهاز بصمة", "FingerprintDevice", dev.Id.ToString(), dev.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<FingerprintDevice>.Ok(dev);
    }

    /// <summary>
    /// استيراد بصمات نصية: كل سطر «اسم الموظف, التاريخ yyyy-MM-dd, الحضور HH:mm, الانصراف HH:mm (اختياري)».
    /// يُنشئ سجل حضور للموظف في ذلك اليوم بمصدر «بصمة»، ويحدّث الأوقات الناقصة في سجل قائم.
    /// </summary>
    public async Task<OperationResult<ImportResult>> ImportAsync(Actor actor, int? deviceId, string? text, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<ImportResult>.Fail("استيراد البصمات من صلاحية المالك أو المدير.", "forbidden");
        var body = text ?? string.Empty;
        if (body.Trim().Length == 0)
            return OperationResult<ImportResult>.Fail("لا توجد بصمات في النص.", "empty");

        FingerprintDevice? dev = deviceId is > 0 ? await _db.FingerprintDevices.FirstOrDefaultAsync(d => d.Id == deviceId, ct) : null;
        var employees = await _db.Employees.AsNoTracking().Where(e => e.IsActive).ToListAsync(ct);
        var records = await _db.AttendanceRecords.Where(a => !a.IsVoid).ToListAsync(ct);
        var errors = new List<string>();
        int added = 0, updated = 0, skipped = 0;
        var lineNo = 0;

        foreach (var raw in body.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim().Trim('\r');
            if (line.Length == 0) continue;
            var parts = line.Split(new[] { ',', '\t', ';' }, StringSplitOptions.TrimEntries);
            if (parts.Length < 3) { errors.Add($"سطر {lineNo}: ناقص (المطلوب: الاسم، التاريخ، الحضور)."); continue; }

            var name = parts[0];
            var matches = employees.Where(e => e.FullName.Trim() == name).ToList();
            if (matches.Count == 0) matches = employees.Where(e => e.FullName.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0) { errors.Add($"سطر {lineNo}: لا موظف باسم «{name}»."); continue; }
            if (matches.Count > 1) { errors.Add($"سطر {lineNo}: الاسم «{name}» يطابق أكثر من موظف، اكتب الاسم كاملًا."); continue; }
            var emp = matches[0];

            if (!DateTime.TryParseExact(parts[1], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var day))
            { errors.Add($"سطر {lineNo}: تاريخ غير صحيح «{parts[1]}»."); continue; }
            if (!TryTime(parts[2], out var inTime))
            { errors.Add($"سطر {lineNo}: وقت حضور غير صحيح «{parts[2]}»."); continue; }
            TimeSpan? outTime = null;
            if (parts.Length > 3 && parts[3].Length > 0)
            {
                if (!TryTime(parts[3], out var ot)) { errors.Add($"سطر {lineNo}: وقت انصراف غير صحيح «{parts[3]}»."); continue; }
                outTime = ot;
            }

            var date = day.ToString("yyyy-MM-dd");
            var existing = records.FirstOrDefault(a => a.EmployeeId == emp.Id && a.Date == date);
            if (existing is null)
            {
                var rec = new AttendanceRecord
                {
                    EmployeeId = emp.Id,
                    OfficeId = emp.OfficeId ?? dev?.OfficeId ?? actor.OfficeId ?? 0,
                    Date = date,
                    CheckInAtUtc = ToUtc(day, inTime),
                    CheckOutAtUtc = outTime is TimeSpan o2 ? ToUtc(day, o2) : null,
                    LateMinutes = 0,
                    EarlyMinutes = 0,
                    Deduction = 0m,
                    Source = dev is null ? "بصمة" : $"بصمة — {dev.Name}",
                    Note = null,
                    CreatedByUserId = actor.UserId,
                    IsVoid = false
                };
                _db.AttendanceRecords.Add(rec);
                records.Add(rec);
                added++;
            }
            else if (existing.CheckInAtUtc is null || existing.CheckOutAtUtc is null)
            {
                existing.CheckInAtUtc ??= ToUtc(day, inTime);
                if (outTime is TimeSpan o3) existing.CheckOutAtUtc ??= ToUtc(day, o3);
                updated++;
            }
            else skipped++;
        }

        if (dev is not null)
        {
            dev.LastImportUtc = _clock.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "استيراد بصمات", "Attendance", dev?.Id.ToString() ?? "0",
            $"أُضيف {added} · حُدِّث {updated} · تُخطّي {skipped} · أخطاء {errors.Count}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ImportResult>.Ok(new ImportResult(added, updated, skipped, errors));
    }

    private static bool TryTime(string raw, out TimeSpan t) =>
        TimeSpan.TryParseExact(raw.Trim(), new[] { @"h\:mm", @"hh\:mm", @"H\:mm" },
            System.Globalization.CultureInfo.InvariantCulture, out t);

    /// <summary>وقت القاهرة المحلي إلى UTC.</summary>
    private static DateTime ToUtc(DateTime day, TimeSpan time)
    {
        var local = DateTime.SpecifyKind(day.Date.Add(time), DateTimeKind.Unspecified);
        return Fmt.FromCairo(local);
    }
}
