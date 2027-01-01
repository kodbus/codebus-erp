using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// القوائم المرجعية للأصناف (البند ٤٤): تصنيفات وماركات ووحدات قياس وأنواع مخازن.
/// إضافة وتعديل وتعطيل بلا حذف، ويُرفض الاسم المكرر داخل نفس القائمة.
/// </summary>
public sealed class ItemRefService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public ItemRefService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ItemRefs (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Kind TEXT NOT NULL DEFAULT 'category',
  Name TEXT NOT NULL, Note TEXT NULL, IsActive INTEGER NOT NULL DEFAULT 1,
  CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);

    public async Task<IReadOnlyList<ItemRef>> ListAsync(string? kind = null, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.ItemRefs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(kind) && ItemRef.Kinds.Contains(kind)) q = q.Where(r => r.Kind == kind);
        return await q.OrderBy(r => r.Kind).ThenByDescending(r => r.IsActive).ThenBy(r => r.Name).Take(500).ToListAsync(ct);
    }

    public async Task<OperationResult<ItemRef>> SaveAsync(Actor actor, int id, string? kind, string? name, string? note,
        bool? isActive, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageOffices) && !Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<ItemRef>.Fail("قوائم الأصناف من صلاحية المالك أو المحاسب.", "forbidden");
        var k = ItemRef.Kinds.Contains(kind) ? kind! : "category";
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<ItemRef>.Fail("الاسم مطلوب (حرفان على الأقل).", "invalid_name");

        var dup = await _db.ItemRefs.AsNoTracking().AnyAsync(r => r.Kind == k && r.Name == n && r.Id != id, ct);
        if (dup) return OperationResult<ItemRef>.Fail($"يوجد «{n}» في نفس القائمة بالفعل.", "duplicate");

        ItemRef? item = id > 0 ? await _db.ItemRefs.FirstOrDefaultAsync(r => r.Id == id, ct) : null;
        if (id > 0 && item is null) return OperationResult<ItemRef>.Fail("العنصر غير موجود.", "not_found");
        if (item is null)
        {
            item = new ItemRef { Kind = k, CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.ItemRefs.Add(item);
        }
        item.Kind = k;
        item.Name = n;
        item.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        if (isActive is bool a) item.IsActive = a;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل قائمة أصناف" : "إضافة قائمة أصناف", "ItemRef", item.Id.ToString(),
            $"{ItemRef.KindName(k)} — {n}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ItemRef>.Ok(item);
    }
}
