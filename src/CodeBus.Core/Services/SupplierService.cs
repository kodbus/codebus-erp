using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>صف مورد في القائمة: بياناته وأرقامه ورصيده.</summary>
public sealed record SupplierRow(int Id, string Name, string Kind, string Phone, int Invoices, decimal Buys, decimal Pays)
{
    public decimal Balance => decimal.Round(Buys - Pays, 2);
}

/// <summary>الموردون ودفعاتهم: الرصيد = فواتير الشراء − الدفعات، ويُرفض أي مبلغ غير موجب.</summary>
public sealed class SupplierService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly TreasuryService _treasury;

    public SupplierService(CodeBusDbContext db, IAppClock clock, AuditService audit, TreasuryService treasury)
    {
        _db = db; _clock = clock; _audit = audit; _treasury = treasury;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Suppliers (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Kind TEXT NULL, Phone TEXT NULL,
  Note TEXT NULL, OfficeId INTEGER NULL, IsActive INTEGER NOT NULL DEFAULT 1, CreatedAtUtc TEXT NOT NULL);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS SupplierPayments (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, SupplierId INTEGER NOT NULL, Amount TEXT NOT NULL DEFAULT '0',
  Date TEXT NOT NULL DEFAULT '', Method TEXT NOT NULL DEFAULT 'نقدي', Note TEXT NULL,
  OfficeId INTEGER NOT NULL DEFAULT 0, CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  TreasuryTransactionId INTEGER NULL);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS SupplierNotes (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, SupplierId INTEGER NOT NULL, Kind TEXT NOT NULL DEFAULT 'credit',
  Amount TEXT NOT NULL DEFAULT '0', Date TEXT NOT NULL DEFAULT '', Reason TEXT NOT NULL DEFAULT '',
  PurchaseInvoiceId INTEGER NULL, Cancelled INTEGER NOT NULL DEFAULT 0, CancelledAtUtc TEXT NULL,
  CancelledByUserId INTEGER NULL, OfficeId INTEGER NOT NULL DEFAULT 0, CreatedAtUtc TEXT NOT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public async Task<IReadOnlyList<SupplierRow>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var suppliers = await _db.Suppliers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
        var invoices = await _db.PurchaseInvoices.AsNoTracking()
            .Where(i => !i.Cancelled)
            .Select(i => new { i.SupplierId, i.Total }).ToListAsync(ct);
        var payments = await _db.SupplierPayments.AsNoTracking()
            .Select(p => new { p.SupplierId, p.Amount }).ToListAsync(ct);
        // إشعارات المورد (البند ٤١): الدائن يُنقص المستحق والمدين يزيده — بلا خزينة وبلا قيد.
        var notes = await _db.SupplierNotes.AsNoTracking().Where(n => !n.Cancelled)
            .Select(n => new { n.SupplierId, n.Kind, n.Amount }).ToListAsync(ct);

        return suppliers.Select(s => new SupplierRow(
            s.Id, s.Name, s.Kind ?? "—", s.Phone ?? "—",
            invoices.Count(i => i.SupplierId == s.Id),
            invoices.Where(i => i.SupplierId == s.Id).Sum(i => i.Total)
                + notes.Where(n => n.SupplierId == s.Id && n.Kind == "debit").Sum(n => n.Amount)
                - notes.Where(n => n.SupplierId == s.Id && n.Kind == "credit").Sum(n => n.Amount),
            payments.Where(p => p.SupplierId == s.Id).Sum(p => p.Amount))).ToList();
    }

    public async Task<OperationResult<Supplier>> SaveAsync(Actor actor, int id, string name, string? kind, string? phone, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ViewTreasury))
            return OperationResult<Supplier>.Fail("الموردون للمالية فقط.", "forbidden");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<Supplier>.Fail("اسم المورد مطلوب.", "invalid_name");

        Supplier? supplier = id > 0 ? await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, ct) : null;
        if (id > 0 && supplier is null) return OperationResult<Supplier>.Fail("المورد غير موجود.", "not_found");
        if (supplier is null)
        {
            supplier = new Supplier { Name = n, CreatedAtUtc = _clock.UtcNow };
            _db.Suppliers.Add(supplier);
        }
        supplier.Name = n;
        supplier.Kind = string.IsNullOrWhiteSpace(kind) ? null : kind!.Trim();
        supplier.Phone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim();
        supplier.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل مورد" : "مورد جديد", "Supplier", supplier.Id.ToString(), n);
        await _db.SaveChangesAsync(ct);
        return OperationResult<Supplier>.Ok(supplier);
    }

    /// <summary>دفعة لمورد: تُسجَّل هنا وتُنزل من الخزينة كحركة «خارج».</summary>
    public async Task<OperationResult<SupplierPayment>> PayAsync(Actor actor, int supplierId, decimal amount, string? method, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<SupplierPayment>.Fail("تسجيل الدفعات من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<SupplierPayment>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var supplier = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId, ct);
        if (supplier is null) return OperationResult<SupplierPayment>.Fail("المورد غير موجود.", "not_found");
        var officeId = actor.OfficeId ?? 0;

        var movement = await _treasury.AddManualEntryAsync(actor, LedgerDirection.Out, amount,
            "دفعة مورد", $"دفعة للمورد {supplier.Name}", officeId, ct);

        var payment = new SupplierPayment
        {
            SupplierId = supplierId,
            Amount = decimal.Round(amount, 2),
            Date = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
            Method = string.IsNullOrWhiteSpace(method) ? "نقدي" : method!.Trim(),
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            OfficeId = officeId,
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId,
            TreasuryTransactionId = movement.Value?.Id
        };
        _db.SupplierPayments.Add(payment);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "دفعة مورد", "Supplier", supplierId.ToString(), $"{supplier.Name} — {Fmt.Money(amount)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<SupplierPayment>.Ok(payment);
    }

    /// <summary>إضافة إشعار مورد: دائن يُنقص المستحق أو مدين يزيده. لا يمسّ الخزينة ولا يُرحّل قيدًا.</summary>
    public async Task<OperationResult<SupplierNote>> AddNoteAsync(Actor actor, int supplierId, string? kind, decimal amount,
        string? date, string? reason, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<SupplierNote>.Fail("إشعارات الموردين من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<SupplierNote>.Fail("مبلغ الإشعار يجب أن يكون أكبر من صفر.", "invalid_amount");
        var k = kind == "debit" ? "debit" : "credit";
        if (!await _db.Suppliers.AnyAsync(s => s.Id == supplierId, ct))
            return OperationResult<SupplierNote>.Fail("اختر المورد أولًا.", "supplier_required");
        var r = (reason ?? string.Empty).Trim();
        if (r.Length < 2) return OperationResult<SupplierNote>.Fail("سبب الإشعار مطلوب.", "reason_required");
        var d = (date ?? string.Empty).Trim();
        if (!DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            d = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");

        var note = new SupplierNote
        {
            SupplierId = supplierId,
            Kind = k,
            Amount = decimal.Round(amount, 2),
            Date = d,
            Reason = r,
            OfficeId = actor.OfficeId ?? 0,
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId
        };
        _db.SupplierNotes.Add(note);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إشعار مورد", "SupplierNote", note.Id.ToString(), $"{SupplierNote.KindName(k)} — {Fmt.Money(note.Amount)} — {r}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<SupplierNote>.Ok(note);
    }

    /// <summary>إلغاء إشعار بقيد عكسي: يُعلَّم ملغى ولا يُحذف، فيخرج من حساب الرصيد ويبقى أثره.</summary>
    public async Task<OperationResult<SupplierNote>> CancelNoteAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<SupplierNote>.Fail("إلغاء الإشعارات من صلاحية المالك أو المحاسب.", "forbidden");
        var note = await _db.SupplierNotes.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (note is null) return OperationResult<SupplierNote>.Fail("الإشعار غير موجود.", "not_found");
        if (note.Cancelled) return OperationResult<SupplierNote>.Fail("الإشعار ملغى بالفعل.", "already_cancelled");
        note.Cancelled = true;
        note.CancelledAtUtc = _clock.UtcNow;
        note.CancelledByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء إشعار مورد", "SupplierNote", id.ToString(), SupplierNote.KindName(note.Kind) + " — " + Fmt.Money(note.Amount));
        await _db.SaveChangesAsync(ct);
        return OperationResult<SupplierNote>.Ok(note);
    }

    /// <summary>أحدث إشعارات الموردين مع أسماءهم (لعرضها في شاشة الموردين).</summary>
    public sealed record NoteRow(int Id, string Supplier, string Kind, decimal Amount, string Date, string Reason, bool Cancelled);

    public async Task<IReadOnlyList<NoteRow>> RecentNotesAsync(int take = 60, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var notes = await _db.SupplierNotes.AsNoTracking().OrderByDescending(n => n.Id).Take(take).ToListAsync(ct);
        var names = await _db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return notes.Select(n => new NoteRow(n.Id, names.TryGetValue(n.SupplierId, out var nm) ? nm : "—",
            n.Kind, n.Amount, n.Date, n.Reason, n.Cancelled)).ToList();
    }

    /// <summary>إشعارات مورد واحد (للعرض في كشف الحساب).</summary>
    public async Task<IReadOnlyList<SupplierNote>> NotesAsync(int supplierId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.SupplierNotes.AsNoTracking().Where(n => n.SupplierId == supplierId)
            .OrderByDescending(n => n.Id).Take(100).ToListAsync(ct);
    }
}
