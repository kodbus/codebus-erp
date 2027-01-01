using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// نقاط الراكب (قرار المالك ٢٥ ديسمبر): نقطة لكل تذكرة مدفوعة، و١٠ نقاط = ٥٪ خصم على التالية.
/// التذكرة الملغاة أو المستردة تُعكس نقاطها. الاستبدال يُصدر كوبون ٥٪ لمرة واحدة لصاحب الرصيد،
/// فيُطبَّق بنفس مسار الكوبونات المجرَّب. كل حركة بسطر تدقيق.
/// </summary>
public sealed class LoyaltyService
{
    public const int PointsPerTicket = 1;
    public const int PointsForDiscount = 10;
    public const decimal DiscountPercent = 5m;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public LoyaltyService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS LoyaltyPoints (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Phone TEXT NOT NULL DEFAULT '',
  CustomerId INTEGER NULL, TicketId INTEGER NULL,
  Points INTEGER NOT NULL DEFAULT 0,
  Kind TEXT NOT NULL DEFAULT 'earn',
  Reason TEXT NULL, AtUtc TEXT NOT NULL, UserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    private static string Key(string? phone) => (phone ?? string.Empty).Trim();

    public async Task<int> BalanceAsync(string? phone, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var key = Key(phone);
        if (key.Length == 0) return 0;
        var sum = await _db.LoyaltyPoints.AsNoTracking().Where(p => p.Phone == key).SumAsync(p => (int?)p.Points, ct) ?? 0;
        return Math.Max(0, sum);
    }

    /// <summary>نقطة لكل تذكرة مدفوعة. التذكرة المجانية أو غير المدفوعة لا تُكسب شيئًا.</summary>
    public async Task EarnForTicketAsync(Ticket ticket, Actor actor, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var key = Key(ticket.PassengerPhone);
        if (key.Length == 0) return;
        if (ticket.PaidAmount <= 0 || ticket.IsFree) return;
        if (ticket.Status != TicketStatus.Issued) return;
        if (await _db.LoyaltyPoints.AnyAsync(p => p.TicketId == ticket.Id && p.Kind == "earn", ct)) return;

        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Phone == key, ct);
        _db.LoyaltyPoints.Add(new LoyaltyPoint
        {
            Phone = key, CustomerId = customer?.Id, TicketId = ticket.Id,
            Points = PointsPerTicket, Kind = "earn",
            Reason = $"تذكرة {ticket.TicketNumber}", AtUtc = _clock.UtcNow, UserId = actor.UserId
        });
        await _db.SaveChangesAsync(ct);
        var balance = await BalanceAsync(key, ct);
        _audit.Log(actor, "نقاط راكب — اكتساب", "LoyaltyPoint", ticket.Id.ToString(),
            $"{key} — +{PointsPerTicket} نقطة عن تذكرة {ticket.TicketNumber} — الرصيد {balance}");
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>عكس نقاط تذكرة أُلغيت أو استُردت — مرة واحدة فقط.</summary>
    public async Task ReverseForTicketAsync(Ticket ticket, Actor actor, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var earn = await _db.LoyaltyPoints.FirstOrDefaultAsync(p => p.TicketId == ticket.Id && p.Kind == "earn", ct);
        if (earn is null) return;
        if (await _db.LoyaltyPoints.AnyAsync(p => p.TicketId == ticket.Id && p.Kind == "reverse", ct)) return;

        _db.LoyaltyPoints.Add(new LoyaltyPoint
        {
            Phone = earn.Phone, CustomerId = earn.CustomerId, TicketId = ticket.Id,
            Points = -Math.Abs(earn.Points), Kind = "reverse",
            Reason = $"إلغاء تذكرة {ticket.TicketNumber}", AtUtc = _clock.UtcNow, UserId = actor.UserId
        });
        await _db.SaveChangesAsync(ct);
        var balance = await BalanceAsync(earn.Phone, ct);
        _audit.Log(actor, "نقاط راكب — عكس", "LoyaltyPoint", ticket.Id.ToString(),
            $"{earn.Phone} — {earn.Points} نقطة مسحوبة عن تذكرة {ticket.TicketNumber} — الرصيد {balance}");
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>استبدال ١٠ نقاط بكوبون خصم ٥٪ لمرة واحدة على التذكرة التالية.</summary>
    public async Task<OperationResult<string>> RedeemAsync(string? phone, Actor actor, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var key = Key(phone);
        if (key.Length == 0) return OperationResult<string>.Fail("لا يوجد رقم هاتف لهذا الرصيد.", "no_phone");
        var balance = await BalanceAsync(key, ct);
        if (balance < PointsForDiscount)
            return OperationResult<string>.Fail(
                $"الرصيد {balance} نقطة — الاستبدال يحتاج {PointsForDiscount} نقاط.", "insufficient_points");

        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Phone == key, ct);
        var code = "PT-" + key[^Math.Min(4, key.Length)..] + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var today = Fmt.ToCairo(_clock.UtcNow);
        var coupon = new Coupon
        {
            Code = code, Kind = "percent", Value = DiscountPercent,
            FromDate = today.ToString("yyyy-MM-dd"),
            ToDate = today.AddDays(90).ToString("yyyy-MM-dd"),
            MaxUses = 1, IsActive = true,
            Note = $"نقاط راكب {key} — {PointsForDiscount} نقاط = {DiscountPercent}٪",
            CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId
        };
        _db.Coupons.Add(coupon);
        _db.LoyaltyPoints.Add(new LoyaltyPoint
        {
            Phone = key, CustomerId = customer?.Id, TicketId = null,
            Points = -PointsForDiscount, Kind = "redeem",
            Reason = $"استبدال بكوبون {code} خصم {DiscountPercent}٪", AtUtc = _clock.UtcNow, UserId = actor.UserId
        });
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "نقاط راكب — استبدال", "LoyaltyPoint", key,
            $"{key} — {PointsForDiscount} نقاط ⇒ كوبون {code} خصم {DiscountPercent}٪ لمرة واحدة — الرصيد {await BalanceAsync(key, ct)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(code);
    }

    public sealed record Row(string Phone, int Balance, int Earned, int Reversed, int Redeemed, DateTime? LastAtUtc);

    public async Task<IReadOnlyList<Row>> TopAsync(int take = 200, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var all = await _db.LoyaltyPoints.AsNoTracking().ToListAsync(ct);
        return all.GroupBy(p => p.Phone)
            .Select(g => new Row(g.Key, Math.Max(0, g.Sum(x => x.Points)),
                g.Where(x => x.Kind == "earn").Sum(x => x.Points),
                g.Where(x => x.Kind == "reverse").Sum(x => -x.Points),
                g.Where(x => x.Kind == "redeem").Sum(x => -x.Points),
                g.Max(x => (DateTime?)x.AtUtc)))
            .OrderByDescending(r => r.Balance).Take(take).ToList();
    }
}
