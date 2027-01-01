using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// إشعارات دائنة ومدينة (البند ٣٢): تسوية على فاتورة أو مستند مستقل، بلا حركة خزينة وبلا قيد.
/// الإلغاء يغيّر الحالة ويحفظ السبب — لا حذف.
/// </summary>
public sealed class CreditNoteService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public CreditNoteService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task<List<CreditNote>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.CreditNotes.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(n => n.OfficeId == oid);
        return await q.OrderByDescending(n => n.Id).Take(200).ToListAsync(ct);
    }

    public async Task<OperationResult<CreditNote>> CreateAsync(Actor actor, int officeId, string kind, int? invoiceId,
        string? customerName, decimal amount, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<CreditNote>.Fail("الإشعارات من صلاحية المالك أو المحاسب.", "forbidden");
        if (!actor.CanAccessOffice(officeId))
            return OperationResult<CreditNote>.Fail("لا يمكنك إصدار إشعار على مكتب آخر.", "forbidden_office");
        var k = kind == "debit" ? "debit" : "credit";
        if (amount <= 0) return OperationResult<CreditNote>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 3) return OperationResult<CreditNote>.Fail("سبب الإشعار مطلوب مكتوبًا.", "reason_required");

        string name = (customerName ?? string.Empty).Trim();
        SalesInvoice? linked = null;
        if (invoiceId is int iid && iid > 0)
        {
            var inv = await _db.SalesInvoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == iid, ct);
            linked = inv;
            if (inv is null) return OperationResult<CreditNote>.Fail("الفاتورة غير موجودة.", "invoice_not_found");
            if (name.Length == 0) name = inv.CustomerName;
            if (amount > inv.GrandTotal) return OperationResult<CreditNote>.Fail("مبلغ الإشعار أكبر من إجمالي الفاتورة.", "amount_too_large");
        }
        else invoiceId = null;
        if (name.Length < 2) return OperationResult<CreditNote>.Fail("اسم العميل مطلوب.", "invalid_customer");

        var now = _clock.UtcNow;
        var prefix = (k == "debit" ? "DN-" : "CN-") + Fmt.ToCairo(now).Year + "-";
        var last = await _db.CreditNotes.AsNoTracking().Where(n => n.Number.StartsWith(prefix))
            .OrderByDescending(n => n.Number).Select(n => n.Number).FirstOrDefaultAsync(ct);
        var seq = 1;
        if (last is not null && int.TryParse(last.Substring(prefix.Length), out var n0)) seq = n0 + 1;

        var note = new CreditNote
        {
            Number = prefix + seq.ToString("0000"),
            Kind = k,
            InvoiceId = invoiceId,
            CustomerName = name,
            Amount = decimal.Round(amount, 2),
            Reason = why,
            IssuedAtUtc = now,
            Status = "issued",
            OfficeId = officeId,
            CreatedBy = actor.UserName,
            CreatedByUserId = actor.UserId
        };
        _db.CreditNotes.Add(note);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, CreditNote.KindName(k), "CreditNote", note.Id.ToString(),
            $"{note.Number} — {note.CustomerName} — {Fmt.Money(note.Amount)} — {why}");
        await _db.SaveChangesAsync(ct);
        await PostAsync(actor, note, linked, ct);
        return OperationResult<CreditNote>.Ok(note);
    }

    public async Task<OperationResult> CancelAsync(Actor actor, int id, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("إلغاء الإشعار من صلاحية المالك أو المحاسب.", "forbidden");
        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 3) return OperationResult.Fail("سبب الإلغاء مطلوب مكتوبًا.", "reason_required");
        var note = await _db.CreditNotes.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (note is null) return OperationResult.Fail("الإشعار غير موجود.", "not_found");
        if (note.Status == "cancelled") return OperationResult.Fail("الإشعار ملغى بالفعل.", "already_cancelled");
        note.Status = "cancelled";
        note.CancelledAtUtc = _clock.UtcNow;
        note.CancelReason = why;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء إشعار", "CreditNote", note.Id.ToString(), $"{note.Number} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// قرار المالك ٢٥ ديسمبر: الإشعار يُرحَّل أيضًا. المبلغ شامل الضريبة، فيُفصل إلى بيع + ضريبة
    /// بنسبة الفاتورة المرتبطة (وصفر إن لم تكن مرتبطة) — إشعار دائن يعكس، وإشعار مدين يماثل.
    /// </summary>
    private async Task PostAsync(Actor actor, CreditNote note, SalesInvoice? linked, CancellationToken ct)
    {
        var pct = linked?.TaxPercent ?? 0m;
        var tax = pct > 0 ? decimal.Round(note.Amount * pct / (100m + pct), 2) : 0m;
        var net = note.Amount - tax;
        var credit = note.Kind != "debit"; // إشعار دائن = عكس البيع

        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>();
        var memo = $"{note.Number} — {note.CustomerName}";
        if (credit)
        {
            lines.Add(("4010", net, 0m, "مردود إيراد"));
            if (tax > 0.004m) lines.Add((await VatCodeAsync(ct), tax, 0m, $"ضريبة {pct:0.##}٪"));
            lines.Add(("1100", 0m, note.Amount, memo));
        }
        else
        {
            lines.Add(("1100", note.Amount, 0m, memo));
            lines.Add(("4010", 0m, net, "إيراد إضافي"));
            if (tax > 0.004m) lines.Add((await VatCodeAsync(ct), 0m, tax, $"ضريبة {pct:0.##}٪"));
        }

        var accounting = new AccountingService(_db, _clock, _audit, new SettingsService(_db));
        var posted = await accounting.AddEntryAsync(actor,
            Fmt.ToCairo(note.IssuedAtUtc).ToString("yyyy-MM-dd"),
            $"{CreditNote.KindName(note.Kind)} {note.Number} — {note.CustomerName}", lines, note.OfficeId, ct);
        if (!posted.Succeeded)
        {
            _audit.Log(actor, "إشعار بلا قيد", "CreditNote", note.Id.ToString(), posted.Error ?? "تعذّر الترحيل");
            await _db.SaveChangesAsync(ct);
            return;
        }
        posted.Value!.SourceType = "credit_note";
        posted.Value.Reference = note.Number;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<string> VatCodeAsync(CancellationToken ct)
    {
        var mapped = (await new SettingsService(_db).GetAsync(SettingsService.MapVat, "", ct)).Trim();
        if (mapped.Length > 0) return mapped;
        var byName = await _db.Accounts.AsNoTracking()
            .Where(a => a.Name.Contains("ضريبة القيمة المضافة") || a.Name.Contains("ضريبة قيمة مضافة"))
            .Select(a => a.Code).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(byName) ? "2030" : byName!;
    }
}
