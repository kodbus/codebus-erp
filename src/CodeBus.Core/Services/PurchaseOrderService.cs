using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>صف أمر شراء مع اسم المورد.</summary>
public sealed record PurchaseOrderRow(int Id, string Number, string Date, string? ExpectedDate, string Supplier,
    decimal Total, string Status, string? Note);

/// <summary>
/// أوامر الشراء واستلامها (البند ٤٠): أمر بمورد ومبلغ وتاريخ وصول متوقع، ثم استلام يُغلق الأمر،
/// أو إلغاء بقيد عكسي لا بالحذف. لا يُرحّل قيدًا ولا يمسّ الخزينة.
/// </summary>
public sealed class PurchaseOrderService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PurchaseOrderService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PurchaseOrders (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Number TEXT NOT NULL DEFAULT '', SupplierId INTEGER NOT NULL,
  Date TEXT NOT NULL DEFAULT '', ExpectedDate TEXT NULL, Total TEXT NOT NULL DEFAULT '0',
  Status TEXT NOT NULL DEFAULT 'open', Note TEXT NULL, ReceivedAtUtc TEXT NULL, ReceivedByUserId INTEGER NULL,
  CancelledAtUtc TEXT NULL, CancelledByUserId INTEGER NULL, OfficeId INTEGER NOT NULL DEFAULT 0,
  CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);

    public async Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var orders = await _db.PurchaseOrders.AsNoTracking()
            .OrderBy(o => o.Status == "open" ? 0 : 1).ThenByDescending(o => o.Id).Take(300).ToListAsync(ct);
        var names = await _db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return orders.Select(o => new PurchaseOrderRow(o.Id, o.Number, o.Date, o.ExpectedDate,
            names.TryGetValue(o.SupplierId, out var n) ? n : "—", o.Total, o.Status, o.Note)).ToList();
    }

    public async Task<OperationResult<PurchaseOrder>> AddAsync(Actor actor, int supplierId, string? date,
        string? expectedDate, decimal total, string? note, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<PurchaseOrder>.Fail("أوامر الشراء من صلاحية المالك أو المحاسب.", "forbidden");
        if (total <= 0) return OperationResult<PurchaseOrder>.Fail("إجمالي الأمر يجب أن يكون أكبر من صفر.", "invalid_total");
        if (!await _db.Suppliers.AnyAsync(s => s.Id == supplierId, ct))
            return OperationResult<PurchaseOrder>.Fail("اختر المورد أولًا.", "supplier_required");

        string Norm(string? d)
        {
            var s = (d ?? string.Empty).Trim();
            return DateTime.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _) ? s : string.Empty;
        }
        var d = Norm(date);
        if (d.Length == 0) d = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        var exp = Norm(expectedDate);

        var year = Fmt.ToCairo(_clock.UtcNow).Year;
        var prefix = $"PO-{year}-";
        var last = await _db.PurchaseOrders.AsNoTracking().Where(o => o.Number.StartsWith(prefix))
            .OrderByDescending(o => o.Number).Select(o => o.Number).FirstOrDefaultAsync(ct);
        var seq = 1;
        if (last is not null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;

        var order = new PurchaseOrder
        {
            Number = prefix + seq.ToString("0000"),
            SupplierId = supplierId,
            Date = d,
            ExpectedDate = exp.Length > 0 ? exp : null,
            Total = decimal.Round(total, 2),
            Status = "open",
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            OfficeId = actor.OfficeId ?? 0,
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId
        };
        _db.PurchaseOrders.Add(order);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "أمر شراء", "PurchaseOrder", order.Id.ToString(), $"{order.Number} — {Fmt.Money(order.Total)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PurchaseOrder>.Ok(order);
    }

    /// <summary>استلام: يفتح ← مُستلَم. لا يُستلم أمر ملغى أو مستلَم قبله.</summary>
    public async Task<OperationResult<PurchaseOrder>> ReceiveAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<PurchaseOrder>.Fail("استلام أوامر الشراء من صلاحية المالك أو المحاسب.", "forbidden");
        var order = await _db.PurchaseOrders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return OperationResult<PurchaseOrder>.Fail("أمر الشراء غير موجود.", "not_found");
        if (order.Status == "cancelled") return OperationResult<PurchaseOrder>.Fail("الأمر ملغى، لا يُستلم.", "cancelled");
        if (order.Status == "received") return OperationResult<PurchaseOrder>.Fail("الأمر مُستلَم بالفعل.", "already_received");
        order.Status = "received";
        order.ReceivedAtUtc = _clock.UtcNow;
        order.ReceivedByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "استلام أمر شراء", "PurchaseOrder", id.ToString(), order.Number);
        await _db.SaveChangesAsync(ct);
        return OperationResult<PurchaseOrder>.Ok(order);
    }

    /// <summary>إلغاء بقيد عكسي: يُعلَّم ملغى ولا يُحذف.</summary>
    public async Task<OperationResult<PurchaseOrder>> CancelAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<PurchaseOrder>.Fail("إلغاء أوامر الشراء من صلاحية المالك أو المحاسب.", "forbidden");
        var order = await _db.PurchaseOrders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return OperationResult<PurchaseOrder>.Fail("أمر الشراء غير موجود.", "not_found");
        if (order.Status == "cancelled") return OperationResult<PurchaseOrder>.Fail("الأمر ملغى بالفعل.", "already_cancelled");
        order.Status = "cancelled";
        order.CancelledAtUtc = _clock.UtcNow;
        order.CancelledByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء أمر شراء", "PurchaseOrder", id.ToString(), order.Number);
        await _db.SaveChangesAsync(ct);
        return OperationResult<PurchaseOrder>.Ok(order);
    }
}
