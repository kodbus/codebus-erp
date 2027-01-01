using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٦٦: الكوبونات. القواعد: الكوبون يخضع لسقف الخصم القائم ولا يجعل السعر سالبًا ·
/// كوبون واحد لكل تذكرة (لا جمع) · الموقوف لا يُقبل · لا حذف، إيقاف فقط.
/// </summary>
public sealed class CouponService
{
    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public CouponService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Coupons (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Code TEXT NOT NULL, Kind TEXT NOT NULL DEFAULT 'percent',
  Value TEXT NOT NULL DEFAULT '0', FromDate TEXT NULL, ToDate TEXT NULL, MaxUses INTEGER NOT NULL DEFAULT 0,
  Note TEXT NULL, IsActive INTEGER NOT NULL DEFAULT 1, CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public sealed record Row(int Id, string Code, string Kind, decimal Value, string? FromDate, string? ToDate,
        int MaxUses, int Uses, decimal TotalDiscount, bool IsActive, string? Note);

    public async Task<IReadOnlyList<Row>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var coupons = await _db.Coupons.AsNoTracking().OrderByDescending(c => c.IsActive).ThenBy(c => c.Code).ToListAsync(ct);
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.CouponCode != null && t.Status == TicketStatus.Issued)
            .Select(t => new { t.CouponCode, t.CouponDiscount }).ToListAsync(ct);
        return coupons.Select(c =>
        {
            var mine = tickets.Where(t => string.Equals(t.CouponCode, c.Code, StringComparison.OrdinalIgnoreCase)).ToList();
            return new Row(c.Id, c.Code, c.Kind, c.Value, c.FromDate, c.ToDate, c.MaxUses,
                mine.Count, decimal.Round(mine.Sum(x => x.CouponDiscount), 2), c.IsActive, c.Note);
        }).ToList();
    }

    public async Task<(bool Ok, string Message)> SaveAsync(int id, string? code, string? kind, decimal value,
        string? fromDate, string? toDate, int maxUses, string? note, int userId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var c = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (c.Length < 3) return (false, "كود الكوبون قصير — ٣ أحرف على الأقل.");
        if (value <= 0) return (false, "قيمة الكوبون يجب أن تكون أكبر من صفر.");
        var k = kind == "amount" ? "amount" : "percent";
        if (k == "percent" && value > 100) return (false, "النسبة لا تتجاوز ١٠٠٪.");
        if (!string.IsNullOrWhiteSpace(fromDate) && !string.IsNullOrWhiteSpace(toDate)
            && string.CompareOrdinal(fromDate, toDate) > 0) return (false, "تاريخ البداية بعد النهاية.");

        var existing = await _db.Coupons.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (id > 0 && existing is null) return (false, "الكوبون غير موجود.");
        if (existing is null)
        {
            if (await _db.Coupons.AnyAsync(x => x.Code == c, ct)) return (false, "هذا الكود مستخدم بالفعل.");
            existing = new Coupon { Code = c, CreatedAtUtc = _clock.UtcNow, CreatedByUserId = userId };
            _db.Coupons.Add(existing);
        }
        else if (!string.Equals(existing.Code, c, StringComparison.OrdinalIgnoreCase))
        {
            if (await _db.Coupons.AnyAsync(x => x.Code == c && x.Id != id, ct)) return (false, "هذا الكود مستخدم بالفعل.");
            existing.Code = c;
        }
        existing.Kind = k;
        existing.Value = decimal.Round(value, 2);
        existing.FromDate = string.IsNullOrWhiteSpace(fromDate) ? null : fromDate!.Trim();
        existing.ToDate = string.IsNullOrWhiteSpace(toDate) ? null : toDate!.Trim();
        existing.MaxUses = Math.Max(0, maxUses);
        existing.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        return (true, id > 0 ? "حُفظ تعديل الكوبون." : "أُضيف الكوبون.");
    }

    /// <summary>إيقاف/تفعيل — لا حذف.</summary>
    public async Task<bool> ToggleAsync(int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var c = await _db.Coupons.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return false;
        c.IsActive = !c.IsActive;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public sealed record Quote(decimal Discount, string Code, string? Error);

    /// <summary>
    /// يحسب خصم الكوبون على سعر التذكرة: لا يتجاوز السقف ولا يُنتج سعرًا سالبًا،
    /// ولا يُجمع مع خصم آخر (يُطبَّق الأعلى قيمةً).
    /// </summary>
    public async Task<Quote> QuoteAsync(string? code, decimal unitPrice, decimal currentDiscount, CancellationToken ct = default)
    {
        var c = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (c.Length == 0) return new Quote(0m, "", null);
        await EnsureTableAsync(ct);
        var coupon = await _db.Coupons.AsNoTracking().FirstOrDefaultAsync(x => x.Code == c, ct);
        if (coupon is null) return new Quote(0m, c, "لا كوبون بهذا الكود.");
        if (!coupon.IsActive) return new Quote(0m, c, "الكوبون موقوف — لا يُقبل.");
        var today = _clock.UtcNow.AddHours(2).ToString("yyyy-MM-dd");
        if (!string.IsNullOrWhiteSpace(coupon.FromDate) && string.CompareOrdinal(today, coupon.FromDate) < 0)
            return new Quote(0m, c, "الكوبون لم يبدأ بعد.");
        if (!string.IsNullOrWhiteSpace(coupon.ToDate) && string.CompareOrdinal(today, coupon.ToDate) > 0)
            return new Quote(0m, c, "انتهت صلاحية الكوبون.");
        if (coupon.MaxUses > 0)
        {
            var used = await _db.Tickets.CountAsync(t => t.CouponCode == coupon.Code && t.Status == TicketStatus.Issued, ct);
            if (used >= coupon.MaxUses) return new Quote(0m, c, "استُنفد عدد استخدامات الكوبون.");
        }

        var value = coupon.Kind == "amount" ? coupon.Value : decimal.Round(unitPrice * coupon.Value / 100m, 2);
        if (value > unitPrice) value = unitPrice;

        // سقف الخصم القائم (بند ٣٤) يحكم الكوبون كما يحكم أي خصم.
        var capRaw = await _settings.GetAsync(SettingsService.SalesMaxDiscountPercent, "", ct);
        if (decimal.TryParse(capRaw, out var capPercent) && capPercent > 0 && unitPrice > 0)
        {
            var capAmount = decimal.Round(unitPrice * capPercent / 100m, 2);
            if (value > capAmount) value = capAmount;
        }

        // لا جمع: الأعلى قيمةً يُطبَّق.
        var final = Math.Max(currentDiscount, value);
        if (final > unitPrice) final = unitPrice;
        return new Quote(decimal.Round(final, 2), coupon.Code, null);
    }
}
