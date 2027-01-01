using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// فاتورة البيع الضريبية (البند ٣١): مستند مستقل عن التذكرة، برقم متسلسل لكل سنة، وسطور بمبالغها
/// ونسبة ضريبة تُقرأ من الإعدادات (**افتراضي صفر حتى يضبطها المالك**)، ومجموع قبل الضريبة والضريبة والإجمالي.
/// قرار المالك ٢٥ ديسمبر: تُرحَّل قيدًا — مدين العميل بكامل المبلغ، دائن الإيراد، ودائن حساب الضريبة 2030 بقيمتها؛
/// وعند نسبة صفر يُرحَّل سطران بلا سطر ضريبة.
/// </summary>
public sealed class SalesInvoiceService
{
    public const string VatPercentKey = "sales.vatPercent";
    public const string CompanyTaxNumberKey = "company.taxNumber";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly SettingsService _settings;

    public SalesInvoiceService(CodeBusDbContext db, IAppClock clock, AuditService audit, SettingsService settings)
    {
        _db = db; _clock = clock; _audit = audit; _settings = settings;
    }

    public sealed class LineInput
    {
        public string? Description { get; set; }
        public decimal Quantity { get; set; } = 1;
        public decimal UnitPrice { get; set; }
        public decimal Discount { get; set; }
    }

    public async Task<decimal> DefaultTaxPercentAsync(CancellationToken ct = default)
        => decimal.TryParse(await _settings.GetAsync(VatPercentKey, "0", ct),
            System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m;

    /// <summary>
    /// هل حُدّد حساب ضريبة القيمة المضافة في دليل الحسابات؟ ما دام غير محدد فلا تُرحَّل الفاتورة قيدًا،
    /// ويجب أن يُقال ذلك صريحًا على الشاشة كي لا يظن المُصدر أن الضريبة دخلت الدفاتر.
    /// </summary>
    /// <summary>كود حساب الضريبة: من ربط الإعدادات، وإلا الحساب المسمّى، وإلا الحساب القياسي 2030.</summary>
    public async Task<string> VatAccountCodeAsync(CancellationToken ct = default)
    {
        var mapped = (await _settings.GetAsync(SettingsService.MapVat, "", ct)).Trim();
        if (mapped.Length > 0) return mapped;
        var byName = await _db.Accounts.AsNoTracking()
            .Where(a => a.Name.Contains("ضريبة القيمة المضافة") || a.Name.Contains("ضريبة قيمة مضافة"))
            .Select(a => a.Code).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(byName) ? "2030" : byName!;
    }

    public async Task<bool> VatAccountConfiguredAsync(CancellationToken ct = default)
    {
        var mapped = await _settings.GetAsync(SettingsService.MapVat, "", ct);
        if (!string.IsNullOrWhiteSpace(mapped)) return true;
        return await _db.Accounts.AsNoTracking()
            .AnyAsync(a => a.Name.Contains("ضريبة القيمة المضافة") || a.Name.Contains("ضريبة قيمة مضافة"), ct);
    }

    public async Task<List<SalesInvoice>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.SalesInvoices.AsNoTracking().Include(i => i.Lines).AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(i => i.OfficeId == oid);
        return await q.OrderByDescending(i => i.Id).Take(200).ToListAsync(ct);
    }

    public async Task<SalesInvoice?> GetAsync(Actor actor, int id, CancellationToken ct = default)
    {
        var inv = await _db.SalesInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (inv is null) return null;
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && inv.OfficeId != oid) return null;
        return inv;
    }

    public async Task<OperationResult<SalesInvoice>> CreateAsync(Actor actor, int officeId, string? customerName,
        string? customerTaxNumber, string? customerPhone, IReadOnlyList<LineInput> lines, decimal? taxPercent,
        int? tripId, int? ticketId, string? note, CancellationToken ct = default,
        int? customerId = null, bool applyPriceList = true)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<SalesInvoice>.Fail("إصدار الفواتير من صلاحية المالك أو المحاسب.", "forbidden");
        if (!actor.CanAccessOffice(officeId))
            return OperationResult<SalesInvoice>.Fail("لا يمكنك إصدار فاتورة على مكتب آخر.", "forbidden_office");
        // قائمة أسعار العميل (البند ٣): قائمة العميل نفسه أولًا، وإلا قائمة فئته — تُطبَّق كخصم ظاهر على السطور.
        int? priceListId = null;
        var priceListDiscount = 0m;
        Customer? customer = null;
        if (customerId is int cid && cid > 0)
        {
            customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct);
            if (customer is null)
                return OperationResult<SalesInvoice>.Fail("العميل غير موجود.", "customer_not_found");
            if (applyPriceList)
            {
                // الترتيب على العميل لا يُترجَم على SQLite لقيمة decimal — يُجلب ثم يُرتَّب في الذاكرة.
                var candidates = await _db.PriceLists.AsNoTracking()
                    .Where(p => p.IsActive &&
                        (p.CustomerId == cid ||
                         (p.CustomerId == null && customer.CategoryId != null && p.CustomerCategoryId == customer.CategoryId)))
                    .ToListAsync(ct);
                var list = candidates
                    .OrderByDescending(p => p.CustomerId != null)
                    .ThenByDescending(p => p.DiscountPercent)
                    .FirstOrDefault();
                if (list is not null)
                {
                    priceListId = list.Id;
                    priceListDiscount = list.DiscountPercent;
                }
            }
        }

        var name = (customerName ?? string.Empty).Trim();
        if (name.Length < 2 && customer is not null) name = customer.FullName;
        if (name.Length < 2) return OperationResult<SalesInvoice>.Fail("اسم العميل مطلوب.", "invalid_customer");
        var clean = (lines ?? Array.Empty<LineInput>())
            .Where(l => l is not null && !string.IsNullOrWhiteSpace(l.Description) && l.Quantity > 0 && l.UnitPrice > 0)
            .ToList();
        if (clean.Count == 0) return OperationResult<SalesInvoice>.Fail("أضف سطرًا واحدًا على الأقل بوصف وكمية وسعر.", "no_lines");

        // البند ٣٤: إعدادات البيع — هل الخصم مسموح، وما حده الأقصى على السطر؟
        var discountAllowed = await _settings.GetAsync(SettingsService.SalesDiscountAllowed, "1", ct) != "0";
        if (!discountAllowed && clean.Any(l => l.Discount > 0))
            return OperationResult<SalesInvoice>.Fail("الخصم موقوف من إعدادات البيع.", "discount_not_allowed");
        var capRaw = await _settings.GetAsync(SettingsService.SalesMaxDiscountPercent, "", ct);
        if (decimal.TryParse(capRaw, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var cap) && cap > 0)
        {
            foreach (var l in clean)
            {
                var gross = l.Quantity * l.UnitPrice;
                if (gross <= 0 || l.Discount <= 0) continue;
                var linePct = Math.Round(l.Discount / gross * 100m, 2);
                if (linePct > cap)
                    return OperationResult<SalesInvoice>.Fail(
                        $"خصم السطر «{l.Description}» {linePct:0.##}٪ يتجاوز الحد الأقصى {cap:0.##}٪ المحدد في إعدادات البيع.",
                        "discount_over_cap");
            }
        }

        var pct = taxPercent is decimal p0 && p0 is >= 0 and <= 100 ? p0 : await DefaultTaxPercentAsync(ct);
        var now = _clock.UtcNow;
        var year = Fmt.ToCairo(now).Year;
        var prefix = $"INV-{year}-";
        var last = await _db.SalesInvoices.AsNoTracking()
            .Where(i => i.Number.StartsWith(prefix))
            .OrderByDescending(i => i.Number).Select(i => i.Number).FirstOrDefaultAsync(ct);
        var seq = 1;
        if (last is not null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;

        var inv = new SalesInvoice
        {
            Number = prefix + seq.ToString("0000"),
            IssuedAtUtc = now,
            OfficeId = officeId,
            CustomerName = name,
            CustomerTaxNumber = string.IsNullOrWhiteSpace(customerTaxNumber) ? null : customerTaxNumber!.Trim(),
            CustomerPhone = string.IsNullOrWhiteSpace(customerPhone) ? null : customerPhone!.Trim(),
            CustomerId = customer is null ? null : customer.Id,
            PriceListId = priceListId,
            PriceListDiscount = priceListDiscount,
            TaxPercent = pct,
            TripId = tripId is > 0 ? tripId : null,
            TicketId = ticketId is > 0 ? ticketId : null,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedBy = actor.UserName,
            CreatedByUserId = actor.UserId
        };
        foreach (var l in clean)
        {
            var gross = l.Quantity * l.UnitPrice;
            // خصم قائمة الأسعار يُضاف إلى خصم السطر المكتوب، ولا يلغيه.
            var listDiscount = priceListDiscount > 0 ? decimal.Round(gross * priceListDiscount / 100m, 2) : 0m;
            var lineDiscount = decimal.Round(Math.Max(0m, l.Discount) + listDiscount, 2);
            var lineTotal = decimal.Round(gross - lineDiscount, 2);
            var tax = decimal.Round(lineTotal * pct / 100m, 2);
            inv.Lines.Add(new SalesInvoiceLine
            {
                Description = l.Description!.Trim(),
                Quantity = l.Quantity,
                UnitPrice = decimal.Round(l.UnitPrice, 2),
                Discount = lineDiscount,
                LineTotal = lineTotal,
                TaxAmount = tax
            });
        }
        inv.SubTotal = inv.Lines.Sum(l => l.LineTotal);
        inv.TaxTotal = inv.Lines.Sum(l => l.TaxAmount);
        inv.GrandTotal = inv.SubTotal + inv.TaxTotal;

        _db.SalesInvoices.Add(inv);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إصدار فاتورة", "SalesInvoice", inv.Id.ToString(),
            $"{inv.Number} — {inv.CustomerName} — {Fmt.Money(inv.GrandTotal)} (ضريبة {pct}٪"
            + (priceListDiscount > 0 ? $" · قائمة أسعار {priceListDiscount:0.##}٪" : "") + ")");
        await _db.SaveChangesAsync(ct);

        // قرار المالك ٢٥ ديسمبر: تُرحَّل الفاتورة الضريبية — مدين العميل بكامل المبلغ،
        // دائن إيراد التذاكر بقيمة البيع، ودائن حساب الضريبة بقيمتها. وعند نسبة صفر: سطران بلا سطر ضريبة.
        await PostAsync(actor, inv, ct);
        return OperationResult<SalesInvoice>.Ok(inv);
    }

    /// <summary>ترحيل قيد الفاتورة: سطران عند نسبة صفر، وثلاثة عند وجود ضريبة.</summary>
    private async Task PostAsync(Actor actor, SalesInvoice inv, CancellationToken ct)
    {
        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>
        {
            ("1100", inv.GrandTotal, 0m, $"فاتورة {inv.Number} — {inv.CustomerName}"),
            ("4010", 0m, inv.SubTotal, "إيراد تذاكر")
        };
        if (inv.TaxTotal > 0.004m)
        {
            var vatCode = await VatAccountCodeAsync(ct);
            lines.Add((vatCode, 0m, inv.TaxTotal, $"ضريبة {inv.TaxPercent:0.##}٪"));
        }

        var accounting = new AccountingService(_db, _clock, _audit, _settings);
        var posted = await accounting.AddEntryAsync(actor,
            Fmt.ToCairo(inv.IssuedAtUtc).ToString("yyyy-MM-dd"),
            $"فاتورة ضريبية {inv.Number} — {inv.CustomerName}", lines, inv.OfficeId, ct);
        if (!posted.Succeeded)
        {
            _audit.Log(actor, "فاتورة بلا قيد", "SalesInvoice", inv.Id.ToString(), posted.Error ?? "تعذّر الترحيل");
            await _db.SaveChangesAsync(ct);
            return;
        }
        posted.Value!.SourceType = "sales_invoice";
        posted.Value.Reference = inv.Number;
        await _db.SaveChangesAsync(ct);
    }
}
