using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>صف فاتورة شراء مع اسم المورد.</summary>
public sealed record PurchaseInvoiceRow(int Id, string Date, string Supplier, string Number, string Kind,
    string AccountCode, decimal Total, bool Posted, bool Cancelled);

/// <summary>فواتير المشتريات: تُسجَّل على المورد، وتُلغى بقيد عكسي (لا حذف)، ولا تُقبل فاتورة بلا مورد أو بمبلغ غير موجب.</summary>
public sealed class PurchaseInvoiceService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PurchaseInvoiceService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PurchaseInvoices (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, SupplierId INTEGER NOT NULL, Number TEXT NOT NULL DEFAULT '',
  Date TEXT NOT NULL DEFAULT '', Kind TEXT NULL, AccountCode TEXT NOT NULL DEFAULT '', Total TEXT NOT NULL DEFAULT '0',
  Note TEXT NULL, Posted INTEGER NOT NULL DEFAULT 0, Cancelled INTEGER NOT NULL DEFAULT 0,
  CancelledAtUtc TEXT NULL, CancelledByUserId INTEGER NULL, OfficeId INTEGER NOT NULL DEFAULT 0,
  CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);

    public async Task<IReadOnlyList<PurchaseInvoiceRow>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var invoices = await _db.PurchaseInvoices.AsNoTracking().OrderByDescending(i => i.Date).ThenByDescending(i => i.Id).ToListAsync(ct);
        var names = await _db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return invoices.Select(i => new PurchaseInvoiceRow(i.Id, i.Date,
            names.TryGetValue(i.SupplierId, out var n) ? n : "—",
            string.IsNullOrWhiteSpace(i.Number) ? "—" : i.Number,
            string.IsNullOrWhiteSpace(i.Kind) ? "—" : i.Kind!,
            i.AccountCode, i.Total, i.Posted, i.Cancelled)).ToList();
    }

    public async Task<OperationResult<PurchaseInvoice>> AddAsync(Actor actor, int supplierId, string? number,
        string? date, string? kind, string? accountCode, decimal total, string? note, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<PurchaseInvoice>.Fail("تسجيل فواتير الشراء من صلاحية المالك أو المحاسب.", "forbidden");
        if (total <= 0) return OperationResult<PurchaseInvoice>.Fail("إجمالي الفاتورة يجب أن يكون أكبر من صفر.", "invalid_total");
        if (!await _db.Suppliers.AnyAsync(s => s.Id == supplierId, ct))
            return OperationResult<PurchaseInvoice>.Fail("اختر المورد أولًا.", "supplier_required");

        var d = (date ?? string.Empty).Trim();
        if (!DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            d = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");

        var invoice = new PurchaseInvoice
        {
            SupplierId = supplierId,
            Number = (number ?? string.Empty).Trim(),
            Date = d,
            Kind = string.IsNullOrWhiteSpace(kind) ? null : kind!.Trim(),
            AccountCode = (accountCode ?? string.Empty).Trim(),
            Total = decimal.Round(total, 2),
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            Posted = false,
            OfficeId = actor.OfficeId ?? 0,
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId
        };
        _db.PurchaseInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "فاتورة شراء", "PurchaseInvoice", invoice.Id.ToString(), $"{d} — {Fmt.Money(invoice.Total)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PurchaseInvoice>.Ok(invoice);
    }

    /// <summary>إلغاء بقيد عكسي: تُعلَّم ملغاة ولا تُحذف، فلا يضيع أثرها.</summary>
    public async Task<OperationResult> CancelAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("إلغاء الفواتير من صلاحية المالك أو المحاسب.", "forbidden");
        var invoice = await _db.PurchaseInvoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return OperationResult.Fail("الفاتورة غير موجودة.", "not_found");
        if (invoice.Cancelled) return OperationResult.Fail("الفاتورة ملغاة بالفعل.", "already_cancelled");
        invoice.Cancelled = true;
        invoice.CancelledAtUtc = _clock.UtcNow;
        invoice.CancelledByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء فاتورة شراء", "PurchaseInvoice", id.ToString(), $"قيد عكسي — {Fmt.Money(invoice.Total)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
