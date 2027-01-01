using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// لوحة «اليوم» (أمر المالك ٢٩ ديسمبر): أول شاشة يفتحها المالك والمدير.
/// رحلات اليوم وحالتها، تذاكر أمس، الخزائن، الرسائل والتعليقات الجديدة، الأخطاء المسجّلة، وكل مكتب وما عليه.
/// قيد المالك: **أعداد فقط، بلا مبالغ ولا أرباح** — المبالغ تبقى في صفحاتها.
/// </summary>
[Authorize(Roles = "Owner,Manager,Trainer")]
public class TodayController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public TodayController(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<IActionResult> Index(CancellationToken ct = default)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        var nowCairo = TimeZoneInfo.ConvertTimeFromUtc(_clock.UtcNow, tz);
        var todayStartCairo = nowCairo.Date;
        var todayStart = TimeZoneInfo.ConvertTimeToUtc(todayStartCairo, tz);
        var todayEnd = todayStart.AddDays(1);
        var yStart = todayStart.AddDays(-1);

        // رحلات اليوم وحالتها (أعداد فقط)
        var tripsToday = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= todayStart && t.DepartureAtUtc < todayEnd)
            .Select(t => new { t.Status, t.OfficeId })
            .ToListAsync(ct);

        var tripsByStatus = tripsToday
            .GroupBy(t => t.Status)
            .Select(g => new TodayStatusRow(g.Key.Ar(), g.Count()))
            .OrderByDescending(r => r.Count)
            .ToList();

        // تذاكر أمس
        var soldYesterday = await _db.Tickets.AsNoTracking()
            .CountAsync(t => t.IssuedAtUtc >= yStart && t.IssuedAtUtc < todayStart && t.Status == TicketStatus.Issued, ct);
        var cancelledYesterday = await _db.Tickets.AsNoTracking()
            .CountAsync(t => t.CancelledAtUtc != null && t.CancelledAtUtc >= yStart && t.CancelledAtUtc < todayStart, ct);
        var soldToday = await _db.Tickets.AsNoTracking()
            .CountAsync(t => t.IssuedAtUtc >= todayStart && t.IssuedAtUtc < todayEnd && t.Status == TicketStatus.Issued, ct);

        // الخزائن: أعداد فقط (عدد الخزائن، وعدد الحركات اليوم)
        var cashBoxes = await _db.CashBoxes.AsNoTracking().CountAsync(ct);
        var cashMovesToday = await _db.TreasuryTransactions.AsNoTracking()
            .CountAsync(x => x.OccurredAtUtc >= todayStart && x.OccurredAtUtc < todayEnd, ct);

        // الرسائل والتعليقات الجديدة
        var unreadOfficeMessages = await _db.OfficeMessages.AsNoTracking()
            .CountAsync(m => m.SentAtUtc >= todayStart.AddDays(-7) && m.Status == "sent", ct);
        var chatUnread = 0;
        var userId = User.ToActor(Machine.Describe(HttpContext)).UserId;
        var chatSvc = new ChatService(_db, _clock, new AuditService(_db, _clock));
        var actor = User.ToActor(Machine.Describe(HttpContext));
        foreach (var room in await chatSvc.RoomsForAsync(actor, ct))
            chatUnread += await chatSvc.UnreadAsync(actor, room.Key, ct);

        // أخطاء مسجّلة اليوم (من سجل التغييرات: أي إجراء فيه «خطأ» أو فشل)
        var errorsToday = await _db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.OccurredAtUtc >= todayStart && a.OccurredAtUtc < todayEnd
                             && (a.Action.Contains("خطأ") || a.Action.Contains("فشل") || a.Action.Contains("error")), ct);

        // كل مكتب وما عليه (أعداد فقط)
        var offices = await _db.Offices.AsNoTracking()
            .Select(o => new { o.Id, o.Name, o.Group })
            .ToListAsync(ct);
        var ticketsTodayByOffice = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedAtUtc >= todayStart && t.IssuedAtUtc < todayEnd && t.Status == TicketStatus.Issued)
            .GroupBy(t => t.OfficeId)
            .Select(g => new { OfficeId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var ticketMap = ticketsTodayByOffice.ToDictionary(x => x.OfficeId, x => x.Count);
        var tripMap = tripsToday.GroupBy(t => t.OfficeId).ToDictionary(g => g.Key, g => g.Count());
        var officeRows = offices
            .OrderBy(o => o.Group).ThenBy(o => o.Name)
            .Select(o => new TodayOfficeRow(o.Name, o.Group ?? "—",
                tripMap.TryGetValue(o.Id, out var tr) ? tr : 0,
                ticketMap.TryGetValue(o.Id, out var tk) ? tk : 0))
            .ToList();

        // تنبيه «مكتب لم يفتح البرنامج اليوم» (أمر المالك ٢٩ ديسمبر): من دخل اليوم ومن لم يدخل.
        var todayLogins = await _db.LoginAudits.AsNoTracking()
            .Where(l => l.Success && l.AtUtc >= todayStart && l.AtUtc < todayEnd && l.UserId != null)
            .Select(l => l.UserId!.Value)
            .Distinct().ToListAsync(ct);
        var officeOfUser = await _db.Users.AsNoTracking()
            .Where(u => todayLogins.Contains(u.Id) && u.OfficeId != null)
            .Select(u => u.OfficeId!.Value).Distinct().ToListAsync(ct);
        var activeOffices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().Where(o => o.IsActive).ToListAsync(ct))
            .Select(o => new { o.Id, o.Name }).ToList();
        var openedNames = activeOffices.Where(o => officeOfUser.Contains(o.Id)).Select(o => o.Name).ToList();
        var closedNames = activeOffices.Where(o => !officeOfUser.Contains(o.Id)).Select(o => o.Name).ToList();

        var vm = new TodayVm(
            nowCairo.ToString("dd/MM/yyyy"),
            tripsToday.Count,
            tripsByStatus,
            soldToday,
            soldYesterday,
            cancelledYesterday,
            cashBoxes,
            cashMovesToday,
            chatUnread,
            unreadOfficeMessages,
            errorsToday,
            officeRows,
            openedNames,
            closedNames,
            nowCairo.TimeOfDay >= new TimeSpan(10, 0, 0));

        return View(vm);
    }
}

public sealed record TodayStatusRow(string Status, int Count);
public sealed record TodayOfficeRow(string Office, string Group, int Trips, int Tickets);

public sealed record TodayVm(
    string Date,
    int TripsTotal,
    IReadOnlyList<TodayStatusRow> TripsByStatus,
    int SoldToday,
    int SoldYesterday,
    int CancelledYesterday,
    int CashBoxes,
    int CashMovesToday,
    int ChatUnread,
    int OfficeMessages,
    int ErrorsToday,
    IReadOnlyList<TodayOfficeRow> Offices,
    IReadOnlyList<string> OpenedOffices,
    IReadOnlyList<string> ClosedOffices,
    /// <summary>هل تجاوزنا العاشرة صباحًا؟ قبلها يبقى العنوان هادئًا «لم يفتح بعد» (قرار المالك ٢٩ ديسمبر).</summary>
    bool OfficesCutoffPassed);
