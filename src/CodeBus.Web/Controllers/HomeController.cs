using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
public class HomeController : Controller
{
    /// <summary>فحص اتصال خفيف: يقول «متصل» فقط إذا وصل رد فعلي من السيرفر.</summary>
    [AllowAnonymous]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [HttpGet]
    public IActionResult Ping()
    {
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        return Content("{\"ok\":true}", "application/json");
    }

    private readonly CodeBusDbContext _db;
    private readonly TripService _trips;
    private readonly TreasuryService _treasury;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;

    private readonly CodeBus.Web.Infrastructure.PerfTracker _perf;

    public HomeController(CodeBusDbContext db, TripService trips, TreasuryService treasury, AuditService audit, IAppClock clock, SettingsService settings,
        CodeBus.Web.Infrastructure.PerfTracker perf)
    {
        _perf = perf;
        _db = db;
        _trips = trips;
        _treasury = treasury;
        _audit = audit;
        _clock = clock;
        _settings = settings;
    }

    [RequireCapability(Capability.ViewDashboard)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        // أمر المالك ٢٩ ديسمبر (300781604): «احذف شاشة اليوم من البرنامج وارجع الشاشة الرئيسية كما كانت في السابق».
        // أُزيل التحويل إلى «اليوم»: الرئيسية تعرض لوحة التحكم كما كانت قبل «اليوم» (بلا تصميم جديد).
        // صفحة «اليوم» باقية في الكود على مسارها /Today ومخفية من القائمة، حتى لا ينكسر رابط.

        var actor0 = User.ToActor(Machine.Describe(HttpContext));
        // أرصدة بتروآب على الرئيسية (أمر المالك ٣٠ ديسمبر): عرض فقط، بلا نافذة وبلا إشعار.
        try
        {
            var balSvc = new PetroAppBalanceService(_db, _clock);
            ViewData["PetroBalance"] = await balSvc.SnapshotAsync(ct);
            ViewData["PetroThreshold"] = await balSvc.ThresholdAsync(ct);
        }
        catch { /* الرئيسية لا تسقط بسبب بطاقة */ }
        // حساب الاستيراد الآلي: شاشته الوحيدة هي شاشة الاستيراد، لا لوحة التحكم.
        if (actor0.Role == Role.PetroAppImport) return RedirectToAction("Index", "Petroapp");
        var actor = actor0;
        var role = actor.Role;
        // تنبيه دائم: إن كان البيع موقوفًا يظهر شريط أحمر لكل من يدخل، فلا يبقى الإيقاف مفعّلًا بالخطأ.
        ViewData["SalesHold"] = await _settings.IsSalesHoldAsync(ct);
        // بطاقة «حال النظام» (طلب المالك ٢٧ ديسمبر): قراءة فقط، للمالك والمدير.
        if (role is Role.Owner or Role.Manager or Role.Trainer)
        {
            try { ViewData["SystemStatus"] = await HttpContext.RequestServices
                .GetRequiredService<CodeBus.Core.Services.SystemStatusService>().GetAsync(ct); }
            catch { ViewData["SystemStatus"] = null; }
        }
        // عدّاد الموظف الشخصي (طلب المالك ٢٧ ديسمبر): أرقامي أنا اليوم فقط.
        ViewData["MyCounter"] = await new CodeBus.Core.Services.MyCounterService(_db, _clock).TodayAsync(actor, ct);
        // «مناوبتي القادمة» (أمر المالك ٣٠ ديسمبر): سطر واحد على الرئيسية من جدول الورديات الموجود — قراءة فقط.
        try
        {
            var portal = await new CodeBus.Core.Services.EmployeePortalService(_db, new CodeBus.Core.Services.AttendanceService(_db, _clock, new AuditService(_db, _clock)), _clock).LoadAsync(actor, ct);
            ViewData["NextShift"] = portal.Next;
            ViewData["ShiftOffice"] = portal.Employee?.OfficeId is int eo
                ? await _db.Offices.AsNoTracking().Where(o => o.Id == eo).Select(o => o.Name).FirstOrDefaultAsync(ct)
                : null;
        }
        catch { ViewData["NextShift"] = null; }
        // لوحة «المطلوب منك» (البند ٣٦ من ورقة المالك): كل سطر يقود إلى صفحته، ولا تُعرض إن لم يكن فيها شيء.
        if (role is Role.Owner or Role.Manager or Role.Trainer)
        {
            var nowUtc = _clock.UtcNow;
            var soon = nowUtc.AddDays(30);
            var todo = new List<(string Title, int Count, string Url, string Hint)>();

            var noDriver = await _db.Trips.AsNoTracking().CountAsync(t =>
                t.DriverId == null && t.Status == CodeBus.Core.Domain.TripStatus.Scheduled && t.DepartureAtUtc >= nowUtc, ct);
            if (noDriver > 0) todo.Add(("رحلات بلا سائق", noDriver, "/Trips?status=1", "رحلات مجدولة قادمة ولم يُسنَد لها سائق"));

            var unpaid = await _db.Tickets.AsNoTracking().CountAsync(t =>
                t.Status == CodeBus.Core.Domain.TicketStatus.Issued && t.PaidAmount < t.Price, ct);
            if (unpaid > 0) todo.Add(("تذاكر بلا سداد كامل", unpaid, "/Tickets/Search?status=issued", "عليها مبلغ متبقٍّ لم يُحصَّل"));

            var pendingReview = await _db.Tickets.AsNoTracking()
                .CountAsync(t => t.Status == CodeBus.Core.Domain.TicketStatus.PendingReview, ct);
            if (pendingReview > 0) todo.Add(("حجوزات معلّقة للمراجعة", pendingReview, "/#pendingReviewCard", "حجوزات بلا اتصال تعارض مقعدها عند المزامنة"));

            var docs = await _db.FleetDocuments.AsNoTracking().CountAsync(d =>
                d.ExpiresAt != null && d.ExpiresAt >= nowUtc && d.ExpiresAt <= soon, ct);
            if (docs > 0) todo.Add(("مستندات تنتهي خلال ٣٠ يومًا", docs, "/Fleet/Expiry", "رخص وتأمينات تحتاج تجديدًا قريبًا"));

            var openShifts = await _db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Shifts WHERE IsOpen = 1")
                .FirstOrDefaultAsync(ct);
            if (openShifts > 0) todo.Add(("ورديات مفتوحة لم تُقفل", openShifts, "/Treasury/Shift", "افتح كشف الوردية وأقفلها في نهاية العمل"));

            // تنبيه الرحلة الخاسرة قبل إقلاعها (اختيار المالك ٢٦ ديسمبر): الإيراد المتوقع من المباع مقابل المصروف المسجَّل.
            var soonTrips = await _db.Trips.AsNoTracking()
                .Where(t => t.Status == CodeBus.Core.Domain.TripStatus.Scheduled
                            && t.DepartureAtUtc >= nowUtc && t.DepartureAtUtc <= nowUtc.AddHours(48))
                .Select(t => new { t.Id, t.Code, t.LineName, t.DepartureAtUtc, t.SeatCapacity })
                .ToListAsync(ct);
            if (soonTrips.Count > 0)
            {
                var ids = soonTrips.Select(x => x.Id).ToList();
                // الجمع في الذاكرة: SQLite لا يجمع decimal على الخادم (قاعدة مقفولة)، وSQL Server يجمعها.
                var revenueRows = await _db.Tickets.AsNoTracking()
                    .Where(t => ids.Contains(t.TripId) && t.Status == CodeBus.Core.Domain.TicketStatus.Issued)
                    .Select(t => new { t.TripId, t.PaidAmount }).ToListAsync(ct);
                var revenue = revenueRows.GroupBy(t => t.TripId)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.PaidAmount));
                var spendRows = await _db.TreasuryTransactions.AsNoTracking()
                    .Where(t => t.TripId != null && ids.Contains(t.TripId!.Value)
                                && t.Direction == CodeBus.Core.Domain.LedgerDirection.Out)
                    .Select(t => new { TripId = t.TripId!.Value, t.Amount }).ToListAsync(ct);
                var spend = spendRows.GroupBy(t => t.TripId)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
                var losing = soonTrips
                    .Select(t => new
                    {
                        t.Id, t.Code, t.LineName, t.DepartureAtUtc,
                        Revenue = revenue.TryGetValue(t.Id, out var r) ? r : 0m,
                        Expense = spend.TryGetValue(t.Id, out var e) ? e : 0m
                    })
                    .Where(x => x.Expense > 0 && x.Revenue < x.Expense)
                    .Select(x => new { x.Id, x.Code, x.LineName, x.DepartureAtUtc, x.Revenue, x.Expense, Loss = x.Expense - x.Revenue })
                    .OrderByDescending(x => x.Loss).Take(20).ToList();
                if (losing.Count > 0)
                {
                    ViewData["LosingTrips"] = losing;
                    todo.Add(("رحلات قادمة خاسرة", losing.Count, "/#losingTripsCard", "إيرادها المباع أقل من مصروفها المسجَّل — تُدمج أو تُؤجَّل بقرارك"));
                }
            }

            // مكاتب عليها دين (قرار المالك ٢٦ ديسمبر): رصيد خزنتها سالب = دين على المكتب، لا نقص في النقد.
            var officeRows = await _db.TreasuryTransactions.AsNoTracking()
                .Where(t => t.OfficeId != null)
                .Select(t => new { OfficeId = t.OfficeId!.Value, t.Direction, t.Amount }).ToListAsync(ct);
            var byOffice = officeRows.GroupBy(t => t.OfficeId)
                .Select(g => new
                {
                    OfficeId = g.Key,
                    Balance = g.Sum(x => x.Direction == CodeBus.Core.Domain.LedgerDirection.In ? x.Amount : -x.Amount)
                }).ToList();
            var debtOffices = byOffice.Where(x => x.Balance < -0.004m).ToList();
            if (debtOffices.Count > 0)
            {
                var names = await _db.Offices.AsNoTracking()
                    .Where(o => debtOffices.Select(d => d.OfficeId).Contains(o.Id))
                    .ToDictionaryAsync(o => o.Id, o => o.Name, ct);
                ViewData["OfficeDebts"] = debtOffices
                    .Select(d => new { d.OfficeId, Name = names.TryGetValue(d.OfficeId, out var n) ? n : ("مكتب #" + d.OfficeId), Debt = -d.Balance })
                    .OrderByDescending(d => d.Debt).ToList();
                todo.Add(("مكاتب عليها دين", debtOffices.Count, "/Treasury", "رصيد خزنتها سالب — دين متابَع لا نقص في النقد"));
            }

            if (todo.Count > 0) ViewData["MyTodo"] = todo;
        }

        // حجوزات بلا اتصال تعارضت مقاعدها عند المزامنة: بطاقة للمالك والمدير حتى لا يبقى شيء بلا مراجعة (مواصفة ٢٦ ديسمبر).
        if (role is Role.Owner or Role.Manager or Role.Trainer)
        {
            var pending = await _db.Tickets.AsNoTracking()
                .Where(t => t.Status == CodeBus.Core.Domain.TicketStatus.PendingReview)
                .OrderByDescending(t => t.IssuedAtUtc).Take(20).ToListAsync(ct);
            if (pending.Count > 0)
            {
                var trips = await _db.Trips.AsNoTracking()
                    .Where(t => pending.Select(x => x.TripId).Contains(t.Id))
                    .ToDictionaryAsync(t => t.Id, t => t.LineName + " · " + t.Code, ct);
                ViewData["PendingReview"] = pending.Select(t => new
                {
                    t.Id, t.SeatNumber, t.PassengerName, t.PassengerPhone, t.PaidAmount, t.IssuedAtUtc,
                    TripName = trips.TryGetValue(t.TripId, out var n) ? n : ("رحلة " + t.TripId)
                }).ToList();
            }
        }

        // فحص السلامة التلقائي: إن كانت آخر نتيجة مخزَّنة «خطأ» يظهر سطر أحمر واحد للمالك/المدير فقط — بلا إزعاج آخر.
        if (role is Role.Owner or Role.Manager or Role.Trainer)
        {
            var health = HttpContext.RequestServices.GetService<CodeBus.Core.Services.HealthCheckService>();
            if (health is not null)
            {
                // الشريط يعرض آخر فحص فعلي أيًّا كان مصدره (يدوي أو تلقائي) — لا نتيجة قديمة كاذبة.
                var snap = await health.LastAsync(null, ct);
                if (snap is not null && snap.State == "fail")
                {
                    var first = snap.Items.FirstOrDefault(i => i.State == "fail");
                    ViewData["HealthFail"] = $"فحص السلامة التلقائي ({Fmt.DateTime12(snap.RunAtUtc)}): {snap.FailCount} خطأ — {first?.Title}: {first?.Detail}";
                }
            }
        }
        // عدّاد الأداء: للمالك والمدير فقط، ويقيس الخادم لا جهاز المستخدم.
        if (role is Role.Owner or Role.Manager or Role.Trainer) ViewData["Perf"] = _perf.Summary();
        var todayStart = Fmt.FromCairo(Fmt.ToCairo(_clock.UtcNow).Date);
        var todayEnd = todayStart.AddDays(1);

        var officeScope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var upcoming = await _trips.UpcomingAsync(6, actor, ct);
        var sold = await _trips.SoldCountsAsync(upcoming.Select(t => t.Id), ct);
        var canViewTreasury = Permissions.Has(role, Capability.ViewTreasury);
        var canViewAudit = Permissions.Has(role, Capability.ViewAudit);

        // إيراد الشهر ومصروفاته: كلاهما بلا الملغى، والمصروفات بلا الملغاة بقيد عكسي.
        var monthStartCairo = new DateTime(Fmt.ToCairo(_clock.UtcNow).Year, Fmt.ToCairo(_clock.UtcNow).Month, 1);
        var monthStart = Fmt.FromCairo(monthStartCairo);
        var monthEnd = Fmt.FromCairo(monthStartCairo.AddMonths(1));
        var monthTickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedAtUtc >= monthStart && t.IssuedAtUtc < monthEnd && t.Status == TicketStatus.Issued
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => t.Price).ToListAsync(ct);
        var monthExpenses = await _db.Expenses.AsNoTracking()
            .Where(e => e.ReversedAtUtc == null && e.OccurredAtUtc >= monthStart && e.OccurredAtUtc < monthEnd
                        && (officeScope == null || e.OfficeId == officeScope))
            .Select(e => e.Amount).ToListAsync(ct);

        // تذاكر عليها متبقٍ (غير مسددة) في نطاق المستخدم.
        var dueTickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.PaidAmount < t.Price
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.Price, t.PaidAmount }).ToListAsync(ct);

        // إلغاءات هذا الأسبوع: من السبت، عدد فقط بلا مبالغ.
        var cairoToday = Fmt.ToCairo(_clock.UtcNow).Date;
        var daysFromSaturday = ((int)cairoToday.DayOfWeek + 1) % 7;
        var weekStart = Fmt.FromCairo(cairoToday.AddDays(-daysFromSaturday));
        var cancelled = await _db.Tickets.AsNoTracking()
            .Where(t => t.CancelledAtUtc != null && t.CancelledAtUtc >= weekStart
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => t.CancelledByUserId).ToListAsync(ct);
        // أمر المالك ٢١ ديسمبر: لا أسماء أشخاص في الشاشات — يُعرض الدور بدل الاسم.
        var users = await _db.Users.AsNoTracking().Select(u => new { u.Id, u.Role }).ToListAsync(ct);
        var weeklyCancellations = cancelled
            .GroupBy(id => users.FirstOrDefault(x => x.Id == (id ?? 0))?.Role ?? Role.BookingClerk)
            .Select(g => (Name: g.Key.Ar(), Count: g.Count()))
            .OrderByDescending(x => x.Count)
            .ToList();

        // تنبيهات انتهاء رخص الحافلات والسائقين والتأمين — بنفس نص القديمة وترتيبها (DashboardAlerts).
        var busesForAlerts = await _db.Buses.AsNoTracking()
            .Where(b => officeScope == null || b.OfficeId == officeScope)
            .Select(b => new { b.Id, b.Number, b.LicenceExpiry, b.InsuranceExpiry }).ToListAsync(ct);
        var driversForAlerts = await _db.Drivers.AsNoTracking()
            .Where(d => officeScope == null || d.OfficeId == officeScope)
            .Select(d => new { d.FullName, d.LicenceExpiry }).ToListAsync(ct);
        var maintRows = await _db.BusMaintenances.AsNoTracking().Where(m => m.VoidedAtUtc == null)
            .Select(m => new { m.BusId, m.Date, m.NextDate, m.Type }).ToListAsync(ct);
        var alerts = new List<string>(DashboardAlerts.Build(
            _clock.UtcNow,
            busesForAlerts.Select(b => new DashboardAlerts.BusRow(b.Id, b.Number, b.LicenceExpiry, b.InsuranceExpiry)).ToList(),
            driversForAlerts.Select(d => new DashboardAlerts.DriverRow(d.FullName, d.LicenceExpiry)).ToList(),
            maintRows.Select(m => new DashboardAlerts.MaintRow(m.BusId, m.Date, m.NextDate, m.Type)).ToList()));
        // البند ٦١: تنبيه — وكيل تجاوز سقف مستحقات عمولته غير المسوّاة (تنبيه فقط، لا يوقف البيع).
        try
        {
            var agentRows = await new AgentService(_db, _clock, _audit).ListAsync(ct);
            foreach (var ag in agentRows.Where(x => x.IsActive && x.OverLimit))
                alerts.Add($"الوكيل {ag.Name}: مستحقات عمولة غير مسوّاة {ag.Unsettled:0.00} ج.م تجاوزت الحد {ag.CreditLimit:0.00} ج.م.");
        }
        catch
        {
            // لا يُعطّل التنبيه الشاشة إن لم يكن جدول الوكلاء جاهزًا بعد.
        }

        var model = new DashboardViewModel
        {
            TodayTrips = await _db.Trips.CountAsync(t => t.DepartureAtUtc >= todayStart && t.DepartureAtUtc < todayEnd
                                                          && (officeScope == null || t.OfficeId == officeScope), ct),
            TodayTickets = await _db.Tickets.CountAsync(t => t.IssuedAtUtc >= todayStart && t.IssuedAtUtc < todayEnd
                                                             && t.Status == TicketStatus.Issued
                                                             && (officeScope == null || t.OfficeId == officeScope), ct),
            ScheduledTrips = await _db.Trips.CountAsync(t => t.Status == TripStatus.Scheduled
                                                             && (officeScope == null || t.OfficeId == officeScope), ct),
            Balance = canViewTreasury ? await _treasury.BalanceAsync(officeScope, ct) : 0m,
            Upcoming = upcoming,
            Sold = sold,
            RecentAudit = canViewAudit ? await _audit.RecentAsync(8, ct) : Array.Empty<AuditLog>(),
            CanViewAudit = canViewAudit,
            CanViewTreasury = canViewTreasury,
            MonthRevenue = monthTickets.Sum(),
            MonthExpenses = monthExpenses.Sum(),
            DueTicketsCount = dueTickets.Count,
            DueTicketsTotal = dueTickets.Sum(t => t.Price - t.PaidAmount),
            WeeklyCancellations = weeklyCancellations,
            WeekStartLabel = Fmt.ToCairo(weekStart).ToString("yyyy-MM-dd"),
            CanSeeCancellations = Permissions.Has(role, Capability.ManageUsers) || role == Role.Manager,
            UpcomingCount = await _db.Trips.CountAsync(t => t.Status == TripStatus.Scheduled
                                                             && t.DepartureAtUtc >= _clock.UtcNow
                                                             && (officeScope == null || t.OfficeId == officeScope), ct),
            AvailableSeatsToday = await AvailableSeatsTodayAsync(officeScope, todayStart, todayEnd, ct),
            Alerts = alerts
        };

        // ===== لوحة التحكم بنسخة القديمة: كل الأرقام من نفس مصادرها =====
        // «رحلات اليوم» تُحدَّد بتوقيت القاهرة لا بتوقيت الخادم: نقرأ نافذة يومين ونُصفّي في الذاكرة.
        var windowStart = todayStart.AddDays(-1);
        var windowEnd = todayEnd.AddDays(1);
        var todayTrips = (await _db.Trips.AsNoTracking()
                .Where(t => t.DepartureAtUtc >= windowStart && t.DepartureAtUtc < windowEnd
                            && (officeScope == null || t.OfficeId == officeScope))
                .OrderBy(t => t.DepartureAtUtc).ToListAsync(ct))
            .Where(t => t.Status != TripStatus.Cancelled && Fmt.ToCairo(t.DepartureAtUtc).Date == cairoToday)
            .ToList();
        var todayTripIds = todayTrips.Select(t => t.Id).ToList();
        var todayTicketRows = todayTripIds.Count == 0
            ? new List<Ticket>()
            : await _db.Tickets.AsNoTracking().Where(t => todayTripIds.Contains(t.TripId) && t.Status == TicketStatus.Issued).ToListAsync(ct);
        var soldByTrip = todayTicketRows.GroupBy(t => t.TripId).ToDictionary(g => g.Key, g => g.Count());

        var todayIssued = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedAtUtc >= todayStart && t.IssuedAtUtc < todayEnd && t.Status == TicketStatus.Issued
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.PaidAmount }).ToListAsync(ct);
        var todayCancelledCount = await _db.Tickets.AsNoTracking()
            .CountAsync(t => t.CancelledAtUtc != null && t.CancelledAtUtc >= todayStart && t.CancelledAtUtc < todayEnd
                             && (officeScope == null || t.OfficeId == officeScope), ct);
        var cashToday = await _db.TreasuryTransactions.AsNoTracking()
            .Where(x => x.OccurredAtUtc >= todayStart && x.OccurredAtUtc < todayEnd && (officeScope == null || x.OfficeId == officeScope))
            .Select(x => new { x.Direction, x.Amount, x.Category }).ToListAsync(ct);
        // SQLite لا يجمع decimal داخل SQL — الجمع في الذاكرة.
        var fuelTodayRows = await _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null)
            .Where(f => f.Date >= todayStart && f.Date < todayEnd && (officeScope == null || f.OfficeId == officeScope))
            .Select(f => f.Cost).ToListAsync(ct);
        var fuelToday = fuelTodayRows.Sum();
        var expensesTodayRows = await _db.Expenses.AsNoTracking()
            .Where(e => e.ReversedAtUtc == null && e.OccurredAtUtc >= todayStart && e.OccurredAtUtc < todayEnd
                        && (officeScope == null || e.OfficeId == officeScope))
            .Select(e => e.Amount).ToListAsync(ct);
        var expensesToday = expensesTodayRows.Sum();

        // ملخص كل مجموعة مكاتب (الصعيد/القاهرة) — رحلات اليوم وتذاكرها.
        var officesAll = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Group, o.Name }).ToListAsync(ct);
        var groupList = new List<GroupSummary>();
        foreach (var g in new[] { "said", "cairo" })
        {
            var officeIds = officesAll.Where(o => o.Group == g && (officeScope == null || o.Id == officeScope)).Select(o => o.Id).ToList();
            if (officeIds.Count == 0) continue;
            var gTrips = todayTrips.Where(t => officeIds.Contains(t.OfficeId)).ToList();
            var gTicketIds = gTrips.Select(t => t.Id).ToHashSet();
            var gTickets = todayTicketRows.Where(t => gTicketIds.Contains(t.TripId)).ToList();
            var gCancelled = await _db.Tickets.AsNoTracking()
                .CountAsync(t => t.CancelledAtUtc != null && t.CancelledAtUtc >= todayStart && t.CancelledAtUtc < todayEnd
                                 && officeIds.Contains(t.OfficeId), ct);
            groupList.Add(new GroupSummary(g, g == "said" ? "الصعيد" : "القاهرة",
                gTrips.Count, gTickets.Count, gTickets.Sum(t => t.PaidAmount),
                gTickets.Sum(t => Math.Max(0m, t.Price - t.PaidAmount)), gCancelled,
                gTrips.Sum(t => t.SeatCapacity), gTickets.Count));
        }

        // تحصيل التذاكر آخر ٧ أيام.
        var weekStartCairo = cairoToday.AddDays(-6);
        var weekStartUtc = Fmt.FromCairo(weekStartCairo);
        var weekTickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.IssuedAtUtc >= weekStartUtc && t.IssuedAtUtc < todayEnd
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.IssuedAtUtc, t.PaidAmount }).ToListAsync(ct);
        string[] dayNames = { "أحد", "اثنين", "ثلاثاء", "أربعاء", "خميس", "جمعة", "سبت" };
        var bars = new List<DayBar>();
        for (var i = 6; i >= 0; i--)
        {
            var d = cairoToday.AddDays(-i);
            var sum = weekTickets.Where(t => Fmt.ToCairo(t.IssuedAtUtc).Date == d).Sum(t => t.PaidAmount);
            bars.Add(new DayBar(dayNames[(int)d.DayOfWeek], sum, i == 0));
        }

        var monthCairoStart = new DateTime(cairoToday.Year, cairoToday.Month, 1);
        // إيراد الشهر وصافي الشهر كما في القديمة: إيراد رحلات الشهر كلها، وتكلفة الرحلات التي حان موعدها فقط.
        var monthTripsAll = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= Fmt.FromCairo(monthCairoStart) && t.DepartureAtUtc < monthEnd
                        && t.Status != TripStatus.Cancelled && !t.IsExternal
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.Id, t.DepartureAtUtc, t.DriverPay, t.SupervisorPay })
            .ToListAsync(ct);
        var monthTripIds = monthTripsAll.Select(t => t.Id).ToList();
        var monthTripTickets = monthTripIds.Count == 0
            ? new List<Ticket>()
            : await _db.Tickets.AsNoTracking().Where(t => monthTripIds.Contains(t.TripId) && t.Status == TicketStatus.Issued).ToListAsync(ct);
        var monthRevenueTrips = monthTripTickets.Sum(t => t.Price);
        var dueMonthTrips = monthTripsAll.Where(t => t.DepartureAtUtc <= _clock.UtcNow).ToList();
        var dueMonthIds = dueMonthTrips.Select(t => t.Id).ToList();
        var dueTripFuel = dueMonthIds.Count == 0 ? 0m : (await _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null)
            .Where(f => f.TripId != null && dueMonthIds.Contains(f.TripId.Value)).Select(f => f.Cost).ToListAsync(ct)).Sum();
        var dueTripExpenses = dueMonthIds.Count == 0 ? 0m : (await _db.Expenses.AsNoTracking()
            .Where(e => e.ReversedAtUtc == null && e.TripId != null && dueMonthIds.Contains(e.TripId.Value))
            .Select(e => e.Amount).ToListAsync(ct)).Sum();
        var monthCostAll = monthExpenses.Sum() + dueMonthTrips.Sum(t => t.DriverPay + t.SupervisorPay) + dueTripFuel + dueTripExpenses;

        // الرحلات الخارجية المستحقة هذا الشهر.
        var extDue = await _db.Trips.AsNoTracking()
            .Where(t => t.IsExternal && t.Status != TripStatus.Cancelled
                        && t.DepartureAtUtc >= Fmt.FromCairo(monthCairoStart) && t.DepartureAtUtc < monthEnd
                        && t.DepartureAtUtc <= _clock.UtcNow
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.Id, t.TicketPrice }).ToListAsync(ct);
        var extIds = extDue.Select(x => x.Id).ToList();
        var extCostRows = extIds.Count == 0 ? 0m : (await _db.Expenses.AsNoTracking()
            .Where(e => e.ReversedAtUtc == null && e.TripId != null && extIds.Contains(e.TripId.Value))
            .Select(e => e.Amount).ToListAsync(ct)).Sum();

        // أسطر جدول الرحلات (اليوم والقادمة).
        var busesAll = await _db.Buses.AsNoTracking().Select(b => new { b.Id, b.Number }).ToListAsync(ct);
        var driversAll = await _db.Drivers.AsNoTracking().Select(d => new { d.Id, d.FullName }).ToListAsync(ct);
        TripLine ToLine(Trip t)
        {
            var cairo = Fmt.ToCairo(t.DepartureAtUtc);
            var status = t.Status switch
            {
                TripStatus.Scheduled => ("مجدولة", "badge badge-info"),
                TripStatus.Departed => ("في الطريق", "badge badge-warn"),
                TripStatus.Completed => ("مكتملة", "badge badge-ok"),
                TripStatus.Cancelled => ("ملغاة", "badge badge-muted"),
                _ => ("—", "badge badge-muted")
            };
            var grpCode = t.Group ?? officesAll.FirstOrDefault(o => o.Id == t.OfficeId)?.Group;
            var groupName = grpCode == "said" ? "الصعيد" : grpCode == "cairo" ? "القاهرة" : "غير محددة";
            // «الخزنة العام»: حالة إغلاق الرحلة نفسها (إغلاق الرحلة يجعلها مكتملة).
            var closed = t.Status == TripStatus.Completed;
            return new TripLine(t.Id, dayNames[(int)cairo.DayOfWeek] + " " + cairo.ToString("dd/MM/yyyy"),
                Fmt.Time12(t.DepartureAtUtc),
                t.LineName, busesAll.FirstOrDefault(b => b.Id == t.BusId)?.Number ?? "—",
                driversAll.FirstOrDefault(d => d.Id == t.DriverId)?.FullName ?? "—",
                soldByTrip.TryGetValue(t.Id, out var c) ? c : 0, t.SeatCapacity, status.Item1, status.Item2,
                groupName, closed ? "مغلق" : "مفتوح", closed);
        }

        var todayLines = todayTrips.Select(ToLine).ToList();
        var nextLines = upcoming.Where(t => Fmt.ToCairo(t.DepartureAtUtc).Date > cairoToday).Take(6).Select(ToLine).ToList();
        var seatsToday = todayTrips.Sum(t => t.SeatCapacity);
        var soldSeatsToday = todayTicketRows.Count;

        model = new DashboardViewModel
        {
            TodayTrips = model.TodayTrips,
            TodayTickets = model.TodayTickets,
            ScheduledTrips = model.ScheduledTrips,
            Balance = model.Balance,
            Upcoming = model.Upcoming,
            Sold = model.Sold,
            RecentAudit = model.RecentAudit,
            CanViewAudit = model.CanViewAudit,
            CanViewTreasury = model.CanViewTreasury,
            MonthRevenue = model.MonthRevenue,
            MonthExpenses = model.MonthExpenses,
            DueTicketsCount = model.DueTicketsCount,
            DueTicketsTotal = model.DueTicketsTotal,
            WeeklyCancellations = model.WeeklyCancellations,
            WeekStartLabel = model.WeekStartLabel,
            CanSeeCancellations = model.CanSeeCancellations,
            UpcomingCount = model.UpcomingCount,
            AvailableSeatsToday = model.AvailableSeatsToday,
            Alerts = model.Alerts,
            TodayLabel = dayNames[(int)cairoToday.DayOfWeek] + " " + cairoToday.ToString("dd/MM/yyyy"),
            TodaySeats = seatsToday,
            TodaySoldSeats = soldSeatsToday,
            TodayCollected = todayIssued.Sum(t => t.PaidAmount),
            TodayCancelled = todayCancelledCount,
            TodayCashIn = cashToday.Where(x => x.Direction == LedgerDirection.In).Sum(x => x.Amount),
            TodayCashOut = cashToday.Where(x => x.Direction == LedgerDirection.Out).Sum(x => x.Amount),
            TodayCashInCount = cashToday.Count(x => x.Direction == LedgerDirection.In),
            TodayCashOutCount = cashToday.Count(x => x.Direction == LedgerDirection.Out),
            TodayCashKinds = string.Join(" · ", cashToday.GroupBy(x => x.Category)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key + ": " + g.Count())),
            TodayFuel = fuelToday,
            TodayExpensesOnly = expensesToday,
            TodayExpenseCount = expensesTodayRows.Count,
            TodayFuelCount = fuelTodayRows.Count,
            TodayExpenses = expensesToday + fuelToday,
            MonthRevenueAll = monthRevenueTrips + extDue.Sum(t => t.TicketPrice),
            MonthCost = monthCostAll + extCostRows,
            Groups = groupList,
            Last7 = bars,
            OccupancyPercent = seatsToday > 0 ? (int)Math.Round(soldSeatsToday * 100.0 / seatsToday) : 0,
            TodayLines = todayLines,
            NextTrips = nextLines,
            ExternalDueCount = extDue.Count,
            ExternalRevenue = extDue.Sum(t => t.TicketPrice),
            ExternalCost = extCostRows,
            CanSeeMoney = canViewTreasury,
            QuickGroups = QuickGroupsFor(actor, officesAll.FirstOrDefault(o => o.Id == actor.OfficeId)?.Group)
        };

        // تنبيه صمت الحافلات على الرئيسية (أمر المالك ٣٠ ديسمبر): نفس قاعدة شاشة التتبّع.
        try
        {
            var etrack = HttpContext.RequestServices.GetService<CodeBus.Core.Services.ETrackService>();
            var devices = etrack is null
                ? new List<CodeBus.Core.Domain.TrackingDevice>()
                : await etrack.DevicesAsync(ct);
            var watchTrips = await _trips.SearchAsync(new TripQuery { Take = 40, FromUtc = DateTime.UtcNow.AddHours(-12) }, actor, ct);
            ViewData["Silence"] = CodeBus.Core.Services.GpsSilence.Evaluate(watchTrips, devices, DateTime.UtcNow);
        }
        catch { ViewData["Silence"] = new List<CodeBus.Core.Services.GpsSilence.Alert>(); }

        return View(model);
    }

    /// <summary>
    /// أزرار الحجز السريعة في لوحة التحكم كما في القديمة: المدير والمحاسب يريان المجموعتين،
    /// ومسؤول الإقفال مجموعته، والموظف مجموعة مكتبه.
    /// </summary>
    private static IReadOnlyList<string> QuickGroupsFor(Actor actor, string? myOfficeGroup)
    {
        if (actor.SeesAllOffices) return new[] { "said", "cairo" };
        return myOfficeGroup == "said" || myOfficeGroup == "cairo" ? new[] { myOfficeGroup } : Array.Empty<string>();
    }

    /// <summary>مقاعد متاحة اليوم: سعة رحلات اليوم ناقص التذاكر السارية عليها.</summary>
    private async Task<int> AvailableSeatsTodayAsync(int? officeScope, DateTime todayStart, DateTime todayEnd, CancellationToken ct)
    {
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= todayStart && t.DepartureAtUtc < todayEnd
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.Id, t.SeatCapacity }).ToListAsync(ct);
        if (trips.Count == 0) return 0;
        var ids = trips.Select(t => t.Id).ToList();
        var sold = await _db.Tickets.AsNoTracking()
            .Where(t => ids.Contains(t.TripId) && t.Status == TicketStatus.Issued)
            .GroupBy(t => t.TripId).Select(g => new { TripId = g.Key, Count = g.Count() }).ToListAsync(ct);
        return trips.Sum(t => t.SeatCapacity - (sold.FirstOrDefault(s => s.TripId == t.Id)?.Count ?? 0));
    }

    [AllowAnonymous]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        // رقم المرجع نفسه المكتوب في App_Data/diag.log — يقرأه الموظف للمالك فيُربط الخطأ بسطره.
        ViewData["ErrorRef"] = HttpContext.Items["ErrorRef"] as string ?? "—";
        ViewData["ErrorWhen"] = Fmt.DateTime12(DateTime.UtcNow);
        return View();
    }

    /// <summary>صفحة رفض مفهومة لأي صفحة محمية لا يملك الحساب صلاحيتها، أو صفحة غير موجودة.</summary>
    [Route("Denied")]
    [Route("Home/Denied")]   // مسار قديم كان يرجع 404 — يخدم نفس الشاشة الآن (فحص ٢٩ ديسمبر)
    public IActionResult Denied(int code = 403, string? title = null, string? message = null)
    {
        Response.StatusCode = code == 404 ? 404 : 403;
        var model = new CodeBus.Web.Models.DeniedModel
        {
            Code = code,
            Title = title ?? (code == 404 ? "الصفحة غير موجودة" : "غير مصرح لك بعرض هذه الصفحة"),
            Message = message ?? (code == 404
                ? "الرابط الذي فتحته غير موجود أو حُذف. تأكد من الرابط أو ارجع إلى لوحة التحكم."
                : "هذه الصفحة تخص مكتبًا أو صلاحية أخرى. تواصل مع المالك إذا كنت تحتاجها.")
        };
        return View("Denied", model);
    }


    /// <summary>خريطة الوحدات: نسخة حرفية من قائمة القديمة مع حالة كل وحدة.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public IActionResult Modules() => View();

    /// <summary>لوحة المالك: مقارنة المكاتب وأفضل الخطوط وأوقات الذروة.</summary>
    [RequireCapability(Capability.ViewTrips)]
    /// <summary>البند ١٣: حدّا تنبيه الرحلة الضعيفة (نسبة الإشغال وعدد الساعات) — يغيّرهما المالك/المدير.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveWeakTripSettings(int pct, int hours, string? m, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var svc = new CodeBus.Core.Services.WeakTripAlertService(_db, _settings, _clock,
            HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.NotificationService>());
        await svc.SaveThresholdsAsync(pct, hours, ct);
        TempData["Success"] = $"حُفظ حدّ الرحلة الضعيفة: أقل من {Math.Clamp(pct, 1, 100)}٪ إشغال، وتنبيه قبل {Math.Clamp(hours, 1, 72)} ساعة.";
        return RedirectToAction(nameof(Owner), new { m });
    }

    public async Task<IActionResult> Owner(string? m, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var allowed = actor.Role is Role.Owner or Role.Manager or Role.Trainer;
        var nowLocal = Fmt.ToCairo(_clock.UtcNow);
        var month = string.IsNullOrWhiteSpace(m) ? nowLocal.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) : m!;
        var startLocal = DateTime.TryParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var parsed)
            ? parsed : new DateTime(nowLocal.Year, nowLocal.Month, 1);
        month = startLocal.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var startUtc = Fmt.FromCairo(startLocal);
        var endUtc = Fmt.FromCairo(startLocal.AddMonths(1));

        if (!allowed)
            return View(new OwnerDashboardViewModel { Month = month, Allowed = false });

        // أمر المالك ٢٨ ديسمبر: تنبيه «الرحلة الضعيفة» يُقيَّد مرة واحدة في اليوم لكل رحلة عند فتح لوحة المالك.
        // لا يُسقط الصفحة إن فشل: التنبيه إضافة لا شرط.
        try
        {
            var weakSvc = new CodeBus.Core.Services.WeakTripAlertService(_db, _settings, _clock,
                HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.NotificationService>());
            await weakSvc.RaiseForWeakTripsAsync(actor.SeesAllOffices ? (int?)null : actor.OfficeId, ct);
        }
        catch { }

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= startUtc && t.DepartureAtUtc < endUtc && t.Status != TripStatus.Cancelled)
            .Select(t => new { t.Id, t.OfficeId, t.SeatCapacity, t.TicketPrice, t.DepartureAtUtc, t.LineName, t.OriginCity, t.DestinationCity })
            .ToListAsync(ct);
        var ids = trips.Select(t => t.Id).ToList();
        var sold = ids.Count == 0
            ? new List<(int TripId, int N)>()
            : (await _db.Tickets.AsNoTracking()
                .Where(x => ids.Contains(x.TripId) && x.Status != TicketStatus.Cancelled)
                .GroupBy(x => x.TripId)
                .Select(g => new { g.Key, N = g.Count() })
                .ToListAsync(ct)).Select(x => (x.Key, x.N)).ToList();
        var soldMap = sold.ToDictionary(x => x.Item1, x => x.Item2);
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToListAsync(ct);
        string OfficeName(int id) => offices.FirstOrDefault(o => o.Id == id)?.Name ?? "—";

        var passengers = trips.Sum(t => soldMap.TryGetValue(t.Id, out var n) ? n : 0);
        var revenue = trips.Sum(t => (soldMap.TryGetValue(t.Id, out var n) ? n : 0) * t.TicketPrice);
        var capacity = trips.Sum(t => t.SeatCapacity);

        var officeRows = trips
            .GroupBy(t => t.OfficeId)
            .Select(g => new OwnerRow(
                OfficeName(g.Key), g.Count(),
                g.Sum(t => soldMap.TryGetValue(t.Id, out var n) ? n : 0),
                g.Sum(t => t.SeatCapacity),
                g.Sum(t => (soldMap.TryGetValue(t.Id, out var n) ? n : 0) * t.TicketPrice)))
            .OrderByDescending(r => r.Revenue).ToList();

        var routeRows = trips
            .GroupBy(t => string.IsNullOrWhiteSpace(t.LineName)
                ? $"{t.OriginCity} ← {t.DestinationCity}"
                : t.LineName)
            .Select(g => new OwnerRow(
                g.Key, g.Count(),
                g.Sum(t => soldMap.TryGetValue(t.Id, out var n) ? n : 0),
                g.Sum(t => t.SeatCapacity),
                g.Sum(t => (soldMap.TryGetValue(t.Id, out var n) ? n : 0) * t.TicketPrice)))
            .OrderByDescending(r => r.Revenue).Take(10).ToList();

        var hours = trips
            .GroupBy(t => Fmt.ToCairo(t.DepartureAtUtc).ToString("HH", System.Globalization.CultureInfo.InvariantCulture))
            .OrderBy(g => g.Key)
            .Select(g => new OwnerHour(g.Key, g.Sum(t => soldMap.TryGetValue(t.Id, out var n) ? n : 0)))
            .ToList();

        // البند ١٤: توقع إيراد الشهر القادم (تقدير لا وعد).
        CodeBus.Core.Services.RevenueForecastService.Forecast? forecast = null;
        try
        {
            var forecastSvc = new CodeBus.Core.Services.RevenueForecastService(_db, _clock);
            forecast = await forecastSvc.BuildAsync(ct);
        }
        catch { }

        // البند ١٣: رحلات قريبة إشغالها ضعيف + حدّاها من الإعدادات (افتراضيان ٥٠٪ و٦ ساعات).
        IReadOnlyList<CodeBus.Core.Services.WeakTripAlertService.WeakTrip> weak = Array.Empty<CodeBus.Core.Services.WeakTripAlertService.WeakTrip>();
        var weakPct = CodeBus.Core.Services.WeakTripAlertService.DefaultOccupancyPct;
        var weakHours = CodeBus.Core.Services.WeakTripAlertService.DefaultLeadHours;
        try
        {
            var weakSvc = new CodeBus.Core.Services.WeakTripAlertService(_db, _settings, _clock,
                HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.NotificationService>());
            (weakPct, weakHours) = await weakSvc.ThresholdsAsync(ct);
            weak = await weakSvc.FindAsync(actor.SeesAllOffices ? null : actor.OfficeId, ct);
        }
        catch { }

        // البند ١٦: بطاقات الرحلات ملوّنة بالحالة (شهر العرض نفسه).
        var tripIds = trips.Select(t => t.Id).ToList();
        var statusMap = tripIds.Count == 0
            ? new Dictionary<int, TripStatus>()
            : await _db.Trips.AsNoTracking().Where(x => tripIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Status }).ToDictionaryAsync(x => x.Id, x => x.Status, ct);
        var tripCards = trips
            .OrderBy(t => t.DepartureAtUtc)
            .Take(24)
            .Select(t => new OwnerTripCard(
                t.Id,
                string.IsNullOrWhiteSpace(t.LineName) ? $"{t.OriginCity} ← {t.DestinationCity}" : t.LineName!,
                t.DepartureAtUtc,
                statusMap.TryGetValue(t.Id, out var st) ? st : TripStatus.Scheduled,
                soldMap.TryGetValue(t.Id, out var n2) ? n2 : 0,
                t.SeatCapacity))
            .ToList();

        return View(new OwnerDashboardViewModel
        {
            Month = month,
            Allowed = true,
            Trips = trips.Count,
            Passengers = passengers,
            Revenue = revenue,
            Occupancy = capacity > 0 ? (int)Math.Round(passengers * 100.0 / capacity) : 0,
            Offices = officeRows,
            Routes = routeRows,
            Hours = hours,
            Forecast = forecast,
            WeakTrips = weak,
            WeakPct = weakPct,
            WeakHours = weakHours,
            TripCards = tripCards,
            AvgMonthlyRevenue = forecast?.AvgMonthlyRevenue ?? 0m
        });
    }
}
