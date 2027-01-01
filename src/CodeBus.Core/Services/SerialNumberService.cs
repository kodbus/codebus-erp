using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>سجل الأرقام التسلسلية (البند ٤٥): إضافة · عرض · تغيير حالة. لا حذف.</summary>
public sealed class SerialNumberService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public SerialNumberService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public Task<List<PartSerial>> ListAsync(int partId, CancellationToken ct = default) =>
        _db.PartSerials.AsNoTracking().Where(x => x.PartId == partId)
            .OrderByDescending(x => x.Id).ToListAsync(ct);

    public async Task<(int Added, int Skipped, string? Error)> AddRangeAsync(int partId, string? block, string? note, CancellationToken ct = default)
    {
        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return (0, 0, "الصنف غير موجود.");
        if (!string.Equals(part.TrackingType, "serial", StringComparison.OrdinalIgnoreCase))
            return (0, 0, "هذا الصنف غير مُتتبَّع برقم تسلسلي. غيّر طريقة التتبع أولًا.");

        var incoming = (block ?? string.Empty)
            .Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (incoming.Count == 0) return (0, 0, "لم تُدخل أي رقم.");

        var existing = await _db.PartSerials.Where(x => x.PartId == partId)
            .Select(x => x.Serial).ToListAsync(ct);
        var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var skipped = 0;
        foreach (var s in incoming)
        {
            if (!set.Add(s)) { skipped++; continue; }
            _db.PartSerials.Add(new PartSerial
            {
                PartId = partId,
                Serial = s,
                Status = "available",
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                AddedAtUtc = _clock.UtcNow
            });
            added++;
        }
        if (added > 0) await _db.SaveChangesAsync(ct);
        return (added, skipped, null);
    }

    /// <summary>تغيير حالة رقم (صادر/ملغى) — قيد عكسي، بلا حذف.</summary>
    public async Task<bool> SetStatusAsync(int id, string status, CancellationToken ct = default)
    {
        if (status != "issued" && status != "void" && status != "available") return false;
        var row = await _db.PartSerials.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return false;
        row.Status = status;
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
