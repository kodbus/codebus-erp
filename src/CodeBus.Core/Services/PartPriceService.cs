using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة هـ: أسعار القطعة عند أكثر من مورد — يضيف المالك/المدير سعرًا لكل مورد،
/// والشاشة تُظهر الأرخص وتُظهر الفرق عن الأغلى حتى يُقارن قبل الشراء.
/// </summary>
public sealed class PartPriceService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PartPriceService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record Best(string SupplierName, decimal UnitPrice, decimal Spread);

    /// <summary>الأرخص من قائمة أسعار — والفرق بينه وبين الأغلى.</summary>
    public static Best? Cheapest(IEnumerable<PartSupplierPrice> prices)
    {
        var list = prices.Where(p => p.UnitPrice > 0).ToList();
        if (list.Count == 0) return null;
        var min = list.OrderBy(p => p.UnitPrice).ThenBy(p => p.SupplierName).First();
        var max = list.Max(p => p.UnitPrice);
        return new Best(min.SupplierName, min.UnitPrice, decimal.Round(max - min.UnitPrice, 2));
    }

    public async Task<IReadOnlyList<PartSupplierPrice>> ListAsync(int partId, CancellationToken ct = default)
    {
        try
        {
            return await _db.PartSupplierPrices.AsNoTracking().Where(p => p.PartId == partId)
                .OrderBy(p => p.UnitPrice).ToListAsync(ct);
        }
        catch (Exception) { return Array.Empty<PartSupplierPrice>(); }   // الجدول لم يُنشأ بعد في قاعدة قديمة
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<PartSupplierPrice>>> AllAsync(CancellationToken ct = default)
    {
        try
        {
            var all = await _db.PartSupplierPrices.AsNoTracking().OrderBy(p => p.UnitPrice).ToListAsync(ct);
            return all.GroupBy(p => p.PartId).ToDictionary(g => g.Key, g => (IReadOnlyList<PartSupplierPrice>)g.ToList());
        }
        catch (Exception) { return new Dictionary<int, IReadOnlyList<PartSupplierPrice>>(); }
    }

    /// <summary>يضيف سعرًا لمورد أو يحدّث سعره إن كان مسجّلًا (لا تكرار للمورد نفسه).</summary>
    public async Task<OperationResult<PartSupplierPrice>> SaveAsync(Actor actor, int partId, string? supplierName, decimal unitPrice, string? note = null, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageMaintenance) && !Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<PartSupplierPrice>.Fail("أسعار الموردين من صلاحية مسؤول الصيانة أو إدارة الأسطول.", "forbidden");
        var name = (supplierName ?? string.Empty).Trim();
        if (name.Length < 2) return OperationResult<PartSupplierPrice>.Fail("اكتب اسم المورد.", "invalid_supplier");
        if (unitPrice <= 0m) return OperationResult<PartSupplierPrice>.Fail("السعر يجب أن يكون أكبر من صفر.", "invalid_price");
        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return OperationResult<PartSupplierPrice>.Fail("الصنف غير موجود.", "not_found");

        var row = await _db.PartSupplierPrices.FirstOrDefaultAsync(p => p.PartId == partId && p.SupplierName == name, ct);
        var isNew = row is null;
        if (row is null)
        {
            row = new PartSupplierPrice { PartId = partId, SupplierName = name };
            _db.PartSupplierPrices.Add(row);
        }
        var old = row.UnitPrice;
        row.UnitPrice = decimal.Round(unitPrice, 2);
        row.UpdatedAtUtc = _clock.UtcNow;
        row.UpdatedBy = actor.UserName;
        if (!string.IsNullOrWhiteSpace(note)) row.Note = note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, isNew ? "سعر مورد جديد" : "تحديث سعر مورد", "Part", partId.ToString(),
            $"{part.Name} — {name} — {Fmt.Money(row.UnitPrice)}" + (isNew ? "" : $" (كان {Fmt.Money(old)})"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<PartSupplierPrice>.Ok(row);
    }
}
