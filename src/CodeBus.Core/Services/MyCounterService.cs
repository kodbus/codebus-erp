using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// عدّاد الموظف الشخصي (طلب المالك ٢٧ ديسمبر): يرى كل موظف أرقامه هو فقط لليوم —
/// كم تذكرة أصدر وكم قيمتها، وكم حركة نقدية سجّلها وصافيها. لا أرقام زملائه ولا أرقام المكتب.
/// </summary>
public class MyCounterService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public MyCounterService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public sealed record Counter(int Tickets, decimal TicketsValue, int CashEntries, decimal CashIn, decimal CashOut)
    {
        public decimal CashNet => CashIn - CashOut;
        public bool IsEmpty => Tickets == 0 && CashEntries == 0;
    }

    /// <summary>أرقام اليوم (بتوقيت القاهرة) للمستخدم الحالي فقط.</summary>
    public async Task<Counter> TodayAsync(Actor actor, CancellationToken ct = default)
    {
        // حدود اليوم بتوقيت القاهرة عبر المنطقة الزمنية نفسها التي يستخدمها البرنامج
        // (مصر تعيد التوقيت الصيفي +٣ صيفًا، فالطرح الثابت لساعتين كان سيُخطئ نصف السنة).
        var startUtc = Fmt.FromCairo(Fmt.ToCairo(_clock.UtcNow).Date);
        var endUtc = Fmt.FromCairo(Fmt.ToCairo(_clock.UtcNow).Date.AddDays(1));

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedByUserId == actor.UserId
                        && t.IssuedAtUtc >= startUtc && t.IssuedAtUtc < endUtc
                        && t.Status != TicketStatus.Cancelled)
            .Select(t => new { t.PaidAmount })
            .ToListAsync(ct);

        var cash = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.UserId == actor.UserId && t.OccurredAtUtc >= startUtc && t.OccurredAtUtc < endUtc)
            .Select(t => new { t.Direction, t.Amount })
            .ToListAsync(ct);

        return new Counter(
            tickets.Count,
            tickets.Sum(t => t.PaidAmount),
            cash.Count,
            cash.Where(c => c.Direction == LedgerDirection.In).Sum(c => c.Amount),
            cash.Where(c => c.Direction == LedgerDirection.Out).Sum(c => c.Amount));
    }
}
