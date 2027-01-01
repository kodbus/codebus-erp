using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// سجل المفقودات (أمر المالك ٢٥ ديسمبر): تسجيل الغرض، متابعته حتى التسليم أو الإعدام، وبحث بالتاريخ
/// والحالة والحافلة. لا حذف: كل تغيير حالة يُسجَّل في التدقيق، والمستند يبقى برقمه.
/// </summary>
public sealed class LostItemService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public LostItemService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS LostItems (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Number TEXT NOT NULL DEFAULT '',
  FoundAtUtc TEXT NOT NULL,
  BusId INTEGER NULL, BusNumber TEXT NULL, TripId INTEGER NULL, LineName TEXT NULL,
  Description TEXT NOT NULL DEFAULT '', StoragePlace TEXT NULL, FoundByName TEXT NULL,
  Status INTEGER NOT NULL DEFAULT 1,
  ReceiverName TEXT NULL, ReceiverPhone TEXT NULL, DeliveredAtUtc TEXT NULL, DeliveredByUserId INTEGER NULL,
  Note TEXT NULL, OfficeId INTEGER NOT NULL DEFAULT 0, CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  CreatedAtUtc TEXT NOT NULL);", ct);
    }

    public sealed record CreateInput(string Description, DateTime FoundAtUtc, int? BusId, string? BusNumber,
        int? TripId, string? LineName, string? StoragePlace, string? FoundByName, string? Note);

    public async Task<OperationResult<LostItem>> CreateAsync(Actor actor, CreateInput input, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var desc = (input.Description ?? string.Empty).Trim();
        if (desc.Length < 3) return OperationResult<LostItem>.Fail("اكتب وصف الغرض المفقود.", "description_required");
        var now = _clock.UtcNow;
        var prefix = "LI-" + Fmt.ToCairo(input.FoundAtUtc).ToString("yyyyMMdd") + "-";
        var last = await _db.LostItems.AsNoTracking().Where(l => l.Number.StartsWith(prefix))
            .OrderByDescending(l => l.Number).Select(l => l.Number).FirstOrDefaultAsync(ct);
        var seq = 1;
        if (last is not null && int.TryParse(last[^4..], out var n)) seq = n + 1;
        var number = prefix + seq.ToString("D4");

        var item = new LostItem
        {
            Number = number, FoundAtUtc = input.FoundAtUtc, Description = desc,
            BusId = input.BusId, BusNumber = input.BusNumber, TripId = input.TripId,
            LineName = string.IsNullOrWhiteSpace(input.LineName) ? null : input.LineName!.Trim(),
            StoragePlace = string.IsNullOrWhiteSpace(input.StoragePlace) ? null : input.StoragePlace!.Trim(),
            FoundByName = string.IsNullOrWhiteSpace(input.FoundByName) ? null : input.FoundByName!.Trim(),
            Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note!.Trim(),
            Status = LostItemStatus.Registered,
            OfficeId = actor.OfficeId ?? 0, CreatedByUserId = actor.UserId, CreatedAtUtc = now
        };
        if (item.BusId is int bid && string.IsNullOrWhiteSpace(item.BusNumber))
            item.BusNumber = await _db.Buses.AsNoTracking().Where(b => b.Id == bid).Select(b => b.Number).FirstOrDefaultAsync(ct);
        if (item.TripId is int tid && item.LineName is null)
            item.LineName = await _db.Trips.AsNoTracking().Where(t => t.Id == tid).Select(t => t.LineName).FirstOrDefaultAsync(ct);

        _db.LostItems.Add(item);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تسجيل غرض مفقود", "LostItem", item.Id.ToString(), $"{number} — {desc}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<LostItem>.Ok(item);
    }

    public async Task<IReadOnlyList<LostItem>> ListAsync(int? officeId = null, string? status = null,
        DateTime? fromUtc = null, DateTime? toUtc = null, string? q = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var items = _db.LostItems.AsNoTracking().AsQueryable();
        if (officeId is int oid) items = items.Where(l => l.OfficeId == oid);
        if (fromUtc is DateTime f) items = items.Where(l => l.FoundAtUtc >= f);
        if (toUtc is DateTime t) items = items.Where(l => l.FoundAtUtc < t);
        if (Enum.TryParse<LostItemStatus>(status, true, out var st)) items = items.Where(l => l.Status == st);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            items = items.Where(l => l.Description.Contains(term) || l.Number.Contains(term)
                || (l.BusNumber != null && l.BusNumber.Contains(term))
                || (l.ReceiverName != null && l.ReceiverName.Contains(term))
                || (l.ReceiverPhone != null && l.ReceiverPhone.Contains(term)));
        }
        return await items.OrderByDescending(l => l.FoundAtUtc).Take(500).ToListAsync(ct);
    }

    /// <summary>تسليم الغرض لصاحبه (اسم ورقم) أو إعدامه — بلا حذف، ومع سطر تدقيق.</summary>
    public async Task<OperationResult> DeliverAsync(Actor actor, int id, string receiverName, string? receiverPhone,
        bool dispose = false, string? note = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var item = await _db.LostItems.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (item is null) return OperationResult.Fail("المستند غير موجود.", "not_found");
        if (item.Status != LostItemStatus.Registered)
            return OperationResult.Fail("المستند مُغلق بالفعل — لا يُسلَّم مرتين.", "already_closed");
        var name = (receiverName ?? string.Empty).Trim();
        if (!dispose && name.Length < 2)
            return OperationResult.Fail("اكتب اسم من استلم الغرض.", "receiver_required");

        item.Status = dispose ? LostItemStatus.Disposed : LostItemStatus.Delivered;
        item.ReceiverName = dispose ? null : name;
        item.ReceiverPhone = dispose ? null : (string.IsNullOrWhiteSpace(receiverPhone) ? null : receiverPhone!.Trim());
        item.DeliveredAtUtc = _clock.UtcNow;
        item.DeliveredByUserId = actor.UserId;
        if (!string.IsNullOrWhiteSpace(note)) item.Note = note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, dispose ? "إعدام غرض مفقود" : "تسليم غرض مفقود", "LostItem", item.Id.ToString(),
            $"{item.Number} — {(dispose ? "إعدام" : "تسليم إلى " + item.ReceiverName)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
