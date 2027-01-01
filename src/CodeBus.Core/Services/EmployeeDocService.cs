using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// سجل مستندات الموظفين (البند ٥٤): إضافة وتعديل وإيقاف، وتنبيه على المستندات المنتهية أو القريبة.
/// لا يُحذف مستند: يُوقف فقط، ويبقى في السجل.
/// </summary>
public sealed class EmployeeDocService
{
    public static readonly string[] Kinds = { "عقد عمل", "بطاقة رقم قومي", "شهادة صحية", "تأمين", "مؤهل دراسي", "أخرى" };

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public EmployeeDocService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record Row(int Id, int EmployeeId, string Employee, string Kind, string Title, string? Number,
        DateTime? IssuedOn, DateTime? ExpiresOn, string? Note, bool IsActive, int DaysLeft, bool Expiring, bool Expired);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EmployeeDocuments (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, EmployeeId INTEGER NOT NULL, Kind TEXT NOT NULL,
  Title TEXT NOT NULL, Number TEXT NULL, IssuedOn TEXT NULL, ExpiresOn TEXT NULL, Note TEXT NULL,
  IsActive INTEGER NOT NULL DEFAULT 1, CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public async Task<IReadOnlyList<Row>> ListAsync(int? employeeId, bool includeInactive, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.EmployeeDocuments.AsNoTracking().Include(d => d.Employee).AsQueryable();
        if (employeeId is > 0) q = q.Where(d => d.EmployeeId == employeeId);
        if (!includeInactive) q = q.Where(d => d.IsActive);
        var docs = await q.OrderBy(d => d.ExpiresOn == null).ThenBy(d => d.ExpiresOn).ThenBy(d => d.Title).ToListAsync(ct);
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        return docs.Select(d =>
        {
            var daysLeft = d.ExpiresOn is DateTime ex ? (int)(ex.Date - today).TotalDays : int.MaxValue;
            return new Row(d.Id, d.EmployeeId, d.Employee?.FullName ?? "—", d.Kind, d.Title, d.Number,
                d.IssuedOn, d.ExpiresOn, d.Note, d.IsActive, daysLeft,
                daysLeft != int.MaxValue && daysLeft >= 0 && daysLeft <= 30,
                daysLeft != int.MaxValue && daysLeft < 0);
        }).ToList();
    }

    public async Task<OperationResult<EmployeeDocument>> SaveAsync(Actor actor, int id, int employeeId, string? kind,
        string? title, string? number, string? issuedOn, string? expiresOn, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<EmployeeDocument>.Fail("مستندات الموظفين من صلاحية المالك أو المدير.", "forbidden");
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<EmployeeDocument>.Fail("الموظف غير موجود.", "employee_not_found");
        var t = (title ?? string.Empty).Trim();
        if (t.Length < 2) return OperationResult<EmployeeDocument>.Fail("اسم المستند مطلوب.", "invalid_title");
        var k = string.IsNullOrWhiteSpace(kind) ? "أخرى" : kind!.Trim();
        if (!Kinds.Contains(k)) k = "أخرى";

        DateTime? issued = ParseDate(issuedOn);
        DateTime? expires = ParseDate(expiresOn);
        if (issued is DateTime i0 && expires is DateTime e0 && e0.Date < i0.Date)
            return OperationResult<EmployeeDocument>.Fail("تاريخ الانتهاء قبل تاريخ الإصدار.", "invalid_dates");

        EmployeeDocument? doc = id > 0 ? await _db.EmployeeDocuments.FirstOrDefaultAsync(d => d.Id == id, ct) : null;
        if (id > 0 && doc is null) return OperationResult<EmployeeDocument>.Fail("المستند غير موجود.", "not_found");
        if (doc is null)
        {
            doc = new EmployeeDocument { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.EmployeeDocuments.Add(doc);
        }
        doc.EmployeeId = employeeId;
        doc.Kind = k;
        doc.Title = t;
        doc.Number = string.IsNullOrWhiteSpace(number) ? null : number!.Trim();
        doc.IssuedOn = issued;
        doc.ExpiresOn = expires;
        doc.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل مستند موظف" : "مستند موظف جديد", "EmployeeDocument", doc.Id.ToString(),
            $"{emp.FullName} — {k} — {t}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeDocument>.Ok(doc);
    }

    public async Task<OperationResult<EmployeeDocument>> ToggleAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<EmployeeDocument>.Fail("مستندات الموظفين من صلاحية المالك أو المدير.", "forbidden");
        var doc = await _db.EmployeeDocuments.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return OperationResult<EmployeeDocument>.Fail("المستند غير موجود.", "not_found");
        doc.IsActive = !doc.IsActive;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, doc.IsActive ? "تفعيل مستند" : "إيقاف مستند", "EmployeeDocument", doc.Id.ToString(), doc.Title);
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeDocument>.Ok(doc);
    }

    private static DateTime? ParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return DateTime.TryParseExact(s.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    }
}
