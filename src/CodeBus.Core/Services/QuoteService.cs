using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// عروض الأسعار (البند ٣٧): عرض للعميل بأسعاره وصلاحيته، لا يمسّ الخزينة ولا يُرحّل قيدًا.
/// عند القبول يُحوَّل إلى فاتورة ضريبية بنفس السطور، ويبقى مرجع الفاتورة على العرض.
/// </summary>
public sealed class QuoteService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly SalesInvoiceService _invoices;

    public QuoteService(CodeBusDbContext db, IAppClock clock, AuditService audit, SalesInvoiceService invoices)
    {
        _db = db; _clock = clock; _audit = audit; _invoices = invoices;
    }

    public sealed class QuoteLineInput
    {
        public string? Description { get; set; }
        public decimal Quantity { get; set; } = 1;
        public decimal UnitPrice { get; set; }
        public decimal Discount { get; set; }
    }

    public async Task<List<Quote>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.Quotes.AsNoTracking().Include(x => x.Lines).AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(x => x.OfficeId == oid);
        return await q.OrderByDescending(x => x.Id).Take(200).ToListAsync(ct);
    }

    public async Task<Quote?> GetAsync(Actor actor, int id, CancellationToken ct = default)
    {
        var q = await _db.Quotes.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return null;
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && q.OfficeId != oid) return null;
        return q;
    }

    public async Task<OperationResult<Quote>> CreateAsync(Actor actor, int officeId, string? customerName, string? customerPhone,
        IReadOnlyList<QuoteLineInput> lines, decimal? taxPercent, string? validUntil, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<Quote>.Fail("إصدار عروض الأسعار من صلاحية المالك أو المحاسب.", "forbidden");
        if (!actor.CanAccessOffice(officeId))
            return OperationResult<Quote>.Fail("لا يمكنك إصدار عرض على مكتب آخر.", "forbidden_office");
        var name = (customerName ?? string.Empty).Trim();
        if (name.Length < 2) return OperationResult<Quote>.Fail("اسم العميل مطلوب.", "invalid_customer");
        var clean = (lines ?? Array.Empty<QuoteLineInput>())
            .Where(l => l is not null && !string.IsNullOrWhiteSpace(l.Description) && l.Quantity > 0 && l.UnitPrice > 0).ToList();
        if (clean.Count == 0) return OperationResult<Quote>.Fail("أضف سطرًا واحدًا على الأقل بوصف وكمية وسعر.", "no_lines");

        var pct = taxPercent is decimal p0 && p0 is >= 0 and <= 100 ? p0 : await _invoices.DefaultTaxPercentAsync(ct);
        var now = _clock.UtcNow;
        DateTime valid = Fmt.ToCairo(now).Date.AddDays(7);
        if (!string.IsNullOrWhiteSpace(validUntil) && DateTime.TryParse(validUntil, out var v)) valid = v.Date;

        var year = Fmt.ToCairo(now).Year;
        var prefix = $"QT-{year}-";
        var last = await _db.Quotes.AsNoTracking().Where(q => q.Number.StartsWith(prefix))
            .OrderByDescending(q => q.Number).Select(q => q.Number).FirstOrDefaultAsync(ct);
        var seq = 1;
        if (last is not null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;

        var quote = new Quote
        {
            Number = prefix + seq.ToString("0000"),
            IssuedAtUtc = now,
            ValidUntil = valid,
            OfficeId = officeId,
            CustomerName = name,
            CustomerPhone = string.IsNullOrWhiteSpace(customerPhone) ? null : customerPhone!.Trim(),
            TaxPercent = pct,
            Status = "open",
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedBy = actor.UserName,
            CreatedByUserId = actor.UserId
        };
        foreach (var l in clean)
        {
            quote.Lines.Add(new QuoteLine
            {
                Description = l.Description!.Trim(),
                Quantity = l.Quantity,
                UnitPrice = decimal.Round(l.UnitPrice, 2),
                Discount = decimal.Round(Math.Max(0m, l.Discount), 2),
                LineTotal = decimal.Round(l.Quantity * l.UnitPrice - Math.Max(0m, l.Discount), 2)
            });
        }
        quote.SubTotal = quote.Lines.Sum(l => l.LineTotal);
        quote.TaxTotal = decimal.Round(quote.SubTotal * pct / 100m, 2);
        quote.GrandTotal = quote.SubTotal + quote.TaxTotal;

        _db.Quotes.Add(quote);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "عرض سعر", "Quote", quote.Id.ToString(),
            $"{quote.Number} — {quote.CustomerName} — {Fmt.Money(quote.GrandTotal)} صالح حتى {quote.ValidUntil:yyyy-MM-dd}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Quote>.Ok(quote);
    }

    /// <summary>تحويل العرض إلى فاتورة ضريبية بنفس السطور (مرة واحدة).</summary>
    public async Task<OperationResult<SalesInvoice>> ConvertAsync(Actor actor, int id, CancellationToken ct = default)
    {
        var quote = await _db.Quotes.Include(q => q.Lines).FirstOrDefaultAsync(q => q.Id == id, ct);
        if (quote is null) return OperationResult<SalesInvoice>.Fail("العرض غير موجود.", "not_found");
        if (quote.Status == "converted") return OperationResult<SalesInvoice>.Fail("العرض محوَّل إلى فاتورة بالفعل.", "already_converted");
        if (quote.Status == "cancelled") return OperationResult<SalesInvoice>.Fail("العرض ملغى.", "cancelled");

        var result = await _invoices.CreateAsync(actor, quote.OfficeId, quote.CustomerName, null, quote.CustomerPhone,
            quote.Lines.Select(l => new SalesInvoiceService.LineInput
            {
                Description = l.Description, Quantity = l.Quantity, UnitPrice = l.UnitPrice, Discount = l.Discount
            }).ToList(), quote.TaxPercent, null, null, $"محوَّل من عرض السعر {quote.Number}", ct);
        if (!result.Succeeded) return result;

        quote.Status = "converted";
        quote.InvoiceId = result.Value!.Id;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحويل عرض إلى فاتورة", "Quote", quote.Id.ToString(), $"{quote.Number} ← {result.Value.Number}");
        await _db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<OperationResult> CancelAsync(Actor actor, int id, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("إلغاء العرض من صلاحية المالك أو المحاسب.", "forbidden");
        var quote = await _db.Quotes.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (quote is null) return OperationResult.Fail("العرض غير موجود.", "not_found");
        if (quote.Status == "converted") return OperationResult.Fail("لا يُلغى عرض صار فاتورة.", "already_converted");
        quote.Status = "cancelled";
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء عرض سعر", "Quote", quote.Id.ToString(),
            $"{quote.Number}" + (string.IsNullOrWhiteSpace(reason) ? "" : $" — {reason!.Trim()}"));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
