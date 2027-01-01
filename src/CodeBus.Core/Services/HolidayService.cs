using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تقويم العطلات (البند ٥٥): كل عطلة باسمها وتاريخها ونوعها وهل هي مدفوعة.
/// تُستخدم لاحقًا في قواعد الجزاءات (لا جزاء على غياب في يوم عطلة) وفي كشف الحضور.
/// لا حذف: العطلة تُوقف فقط.
/// </summary>
public sealed class HolidayService
{
    public static readonly string[] Kinds = { "رسمية", "شركة" };

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public HolidayService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record Row(int Id, string Name, DateTime Date, string DayName, string Kind, bool IsPaid,
        string? Note, bool IsActive, int DaysLeft);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Holidays (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Date TEXT NOT NULL,
  Kind TEXT NOT NULL DEFAULT 'رسمية', IsPaid INTEGER NOT NULL DEFAULT 1, Note TEXT NULL,
  IsActive INTEGER NOT NULL DEFAULT 1, CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public static readonly string[] DayNames = { "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };

    public async Task<IReadOnlyList<Row>> ListAsync(int year, bool includeInactive, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.Holidays.AsNoTracking().Where(h => h.Date.Year == year);
        if (!includeInactive) q = q.Where(h => h.IsActive);
        var rows = await q.OrderBy(h => h.Date).ToListAsync(ct);
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        return rows.Select(h => new Row(h.Id, h.Name, h.Date,
            DayNames[(int)h.Date.DayOfWeek], h.Kind, h.IsPaid, h.Note, h.IsActive,
            (int)(h.Date.Date - today).TotalDays)).ToList();
    }

    /// <summary>هل هذا اليوم عطلة؟ يُستخدم في قواعد الجزاءات والحضور.</summary>
    public async Task<bool> IsHolidayAsync(DateTime day, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var d = day.Date;
        return await _db.Holidays.AnyAsync(h => h.IsActive && h.Date == d, ct);
    }

    public async Task<OperationResult<Holiday>> SaveAsync(Actor actor, int id, string? name, string? date,
        string? kind, bool isPaid, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<Holiday>.Fail("تقويم العطلات من صلاحية المالك أو المدير.", "forbidden");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<Holiday>.Fail("اسم العطلة مطلوب.", "invalid_name");
        if (!DateTime.TryParseExact((date ?? string.Empty).Trim(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
            return OperationResult<Holiday>.Fail("تاريخ العطلة مطلوب.", "invalid_date");
        var k = Kinds.Contains((kind ?? string.Empty).Trim()) ? kind!.Trim() : "رسمية";

        var dup = await _db.Holidays.FirstOrDefaultAsync(h => h.IsActive && h.Date == d && h.Id != id, ct);
        if (dup is not null)
            return OperationResult<Holiday>.Fail($"اليوم مسجَّل عطلة بالفعل: {dup.Name}.", "duplicate_date");

        Holiday? h0 = id > 0 ? await _db.Holidays.FirstOrDefaultAsync(h => h.Id == id, ct) : null;
        if (id > 0 && h0 is null) return OperationResult<Holiday>.Fail("العطلة غير موجودة.", "not_found");
        if (h0 is null)
        {
            h0 = new Holiday { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.Holidays.Add(h0);
        }
        h0.Name = n;
        h0.Date = d.Date;
        h0.Kind = k;
        h0.IsPaid = isPaid;
        h0.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل عطلة" : "عطلة جديدة", "Holiday", h0.Id.ToString(), $"{n} — {d:yyyy-MM-dd}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Holiday>.Ok(h0);
    }

    public async Task<OperationResult<Holiday>> ToggleAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<Holiday>.Fail("تقويم العطلات من صلاحية المالك أو المدير.", "forbidden");
        var h = await _db.Holidays.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (h is null) return OperationResult<Holiday>.Fail("العطلة غير موجودة.", "not_found");
        h.IsActive = !h.IsActive;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, h.IsActive ? "تفعيل عطلة" : "إيقاف عطلة", "Holiday", h.Id.ToString(), h.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<Holiday>.Ok(h);
    }
}
