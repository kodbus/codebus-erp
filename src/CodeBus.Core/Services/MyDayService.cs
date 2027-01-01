using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// «يوميّتي»: يخدم غرضين في البرنامج —
/// (١) بطاقة «عليّ اليوم» في بوابة الموظف (`/Me`): رحلاتي كسائق أو مشرف · تذاكري · طلباتي المعلّقة (البند ٦٨).
/// (٢) شاشة «يوميّتي» (الفكرة ٣، أمر المالك ٢٧ ديسمبر): كل ما فعله الموظف اليوم بالترتيب الزمني من سجل التدقيق،
///     **بسطوره وحده** — لا يرى عمل غيره.
/// قراءة فقط، بلا أي كتابة.
/// </summary>
public sealed class MyDayService
{
    public sealed record TripCard(string Code, string LineName, string BusNumber, string Role,
        DateTime DepartureAtUtc, int Sold, int Capacity, string Status);

    public sealed record MyDay(IReadOnlyList<TripCard> Trips, int TicketsIssued, decimal TicketsTotal, int PendingRequests);

    public sealed record Item(DateTime AtUtc, string Action, string EntityType, string? EntityId, string Details);

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public MyDayService(CodeBusDbContext db, IAppClock clock) { _db = db; _clock = clock; }

    /// <summary>بطاقة «عليّ اليوم» في بوابة الموظف.</summary>
    public async Task<MyDay> BuildAsync(int userId, CancellationToken ct = default)
    {
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var offset = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo").GetUtcOffset(today);
        var from = today - offset;
        var to = from.AddDays(1);

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= from && t.DepartureAtUtc < to
                        && (t.DriverId != null || t.SupervisorId != null))
            .OrderBy(t => t.DepartureAtUtc)
            .Select(t => new
            {
                t.Id, t.Code, t.LineName, t.BusNumber, t.DepartureAtUtc, t.SeatCapacity,
                t.DriverId, t.SupervisorId, t.Status
            })
            .ToListAsync(ct);

        // الربط الصحيح: Trip.DriverId هو معرّف السائق في جدول Drivers، وDriver.UserId هو حساب المستخدم.
        // (المقارنة المباشرة بـuserId كانت ستطابق سائقًا آخر مصادفةً.)
        var driverIds = await _db.Drivers.AsNoTracking().Where(d => d.UserId == userId).Select(d => d.Id).ToListAsync(ct);
        var supervisorIds = await _db.Employees.AsNoTracking().Where(e => e.UserId == userId).Select(e => e.Id).ToListAsync(ct);
        var mine = trips.Where(t =>
            (t.DriverId is int did && driverIds.Contains(did)) ||
            (t.SupervisorId is int sid && supervisorIds.Contains(sid))).ToList();
        var ids = mine.Select(t => t.Id).ToList();
        var sold = ids.Count == 0
            ? new Dictionary<int, int>()
            : await _db.Tickets.AsNoTracking()
                .Where(t => ids.Contains(t.TripId) && t.Status != TicketStatus.Cancelled)
                .GroupBy(t => t.TripId)
                .Select(g => new { TripId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TripId, x => x.Count, ct);

        var cards = mine.Select(t => new TripCard(
            t.Code, t.LineName, t.BusNumber,
            (t.DriverId is int dd && driverIds.Contains(dd) ? "سائق" : "مشرف"),
            t.DepartureAtUtc,
            sold.TryGetValue(t.Id, out var c) ? c : 0,
            t.SeatCapacity,
            t.Status switch
            {
                TripStatus.Scheduled => "مجدولة",
                TripStatus.Departed => "انطلقت",
                TripStatus.Completed => "مكتملة",
                TripStatus.Cancelled => "ملغاة",
                _ => "—"
            })).ToList();

        var myTickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedByUserId == userId && t.IssuedAtUtc >= from && t.IssuedAtUtc < to
                        && t.Status != TicketStatus.Cancelled)
            .Select(t => new { t.Price, t.Discount })
            .ToListAsync(ct);

        // «طلباتي المعلّقة» = طلبات الموافقة المعلّقة + طلبات الإجازة المعلّقة لسجل الموظف المرتبط بهذا الحساب.
        // (قفل MyDayTests يثبت أن الإجازة المعلّقة تُحسب طلبًا معلّقًا.)
        var pendingApprovals = await _db.ApprovalRequests.AsNoTracking()
            .CountAsync(a => a.RequestedByUserId == userId && a.Status == "pending", ct);
        var myEmployeeIds = await _db.Employees.AsNoTracking()
            .Where(e => e.UserId == userId).Select(e => e.Id).ToListAsync(ct);
        var pendingLeaves = myEmployeeIds.Count == 0 ? 0
            : await _db.EmployeeLeaves.AsNoTracking()
                .CountAsync(l => myEmployeeIds.Contains(l.EmployeeId) && l.Status == "pending", ct);
        var pending = pendingApprovals + pendingLeaves;

        return new MyDay(cards, myTickets.Count, myTickets.Sum(t => t.Price - t.Discount), pending);
    }

    /// <summary>سطور المستخدم في يوم القاهرة المطلوب (افتراضيًا اليوم) — لشاشة «يوميّتي».</summary>
    public async Task<IReadOnlyList<Item>> ForUserAsync(int userId, DateTime? cairoDay = null, CancellationToken ct = default)
    {
        var day = (cairoDay ?? Fmt.ToCairo(_clock.UtcNow).Date).Date;
        var offset = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo").GetUtcOffset(day);
        var from = day - offset;
        var to = from.AddDays(1);

        return await _db.AuditLogs.AsNoTracking()
            .Where(a => a.UserId == userId && a.OccurredAtUtc >= from && a.OccurredAtUtc < to)
            .OrderBy(a => a.OccurredAtUtc).ThenBy(a => a.Id)
            .Select(a => new Item(a.OccurredAtUtc, a.Action, a.EntityType, a.EntityId, a.Details))
            .ToListAsync(ct);
    }
}
