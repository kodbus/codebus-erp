using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
public class TreasuryController : Controller
{
    private readonly TreasuryService _treasury;
    private readonly OfficeService _offices;
    private readonly ShiftService _shifts;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly AuditService _auditLog;
    private readonly EmployeeTreasuryService _employeeTreasury;
    private readonly CashBoxService _boxes;
    private readonly ApprovalService _approvals;
    private readonly IWebHostEnvironment _env;

    /// <summary>تنبيه المالك على الحركة الحساسة (فتح خزنة/رصيد أول المدة) — الفكرة ٢.</summary>
    private readonly AlertService _alerts;

    public TreasuryController(TreasuryService treasury, OfficeService offices, ShiftService shifts,
        CodeBus.Core.Data.CodeBusDbContext db, SettingsService settings, AuditService auditLog,
        EmployeeTreasuryService employeeTreasury, CashBoxService boxes, ApprovalService approvals,
        IWebHostEnvironment env, AlertService alerts)
    {
        _env = env;
        _alerts = alerts;
        _approvals = approvals;
        _treasury = treasury;
        _offices = offices;
        _shifts = shifts;
        _db = db;
        _settings = settings;
        _auditLog = auditLog;
        _employeeTreasury = employeeTreasury;
        _boxes = boxes;
    }

    // ===== البند ٢٧: سندات القبض والصرف =====

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Vouchers(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new VoucherService(_db, _clockOf(), _auditLog);
        var boxes = _db.CashBoxes.AsNoTracking().Where(b => b.IsActive);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) boxes = boxes.Where(b => b.OfficeId == oid);
        return View(new VouchersViewModel
        {
            Rows = await svc.ListAsync(actor, ct),
            Boxes = OfficeOrdering.SortBoxes(await boxes.ToListAsync(ct), await _db.Offices.AsNoTracking().ToListAsync(ct)),
            CanManage = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            ExpenseCategories = ExpenseService.Categories
        });
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveReceipt(int cashBoxId, decimal amount, string? party, string? reason, string? note, string? method, CancellationToken ct)
    {
        var result = await new VoucherService(_db, _clockOf(), _auditLog)
            .CreateReceiptAsync(User.ToActor(Machine.Describe(HttpContext)), cashBoxId, amount, party, reason, note, method, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل سند قبض {result.Value!.ReferenceNumber} بمبلغ {Fmt.Money(result.Value.Amount)} ورُحّل قيده."
            : result.Error;
        return RedirectToAction(nameof(Vouchers));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePayment(int cashBoxId, decimal amount, string? party, string? category, string? note, string? method, CancellationToken ct)
    {
        var result = await new VoucherService(_db, _clockOf(), _auditLog)
            .CreatePaymentAsync(User.ToActor(Machine.Describe(HttpContext)), cashBoxId, amount, party, category, note, method, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل سند صرف {result.Value!.ReferenceNumber} بمبلغ {Fmt.Money(result.Value.Amount)} ورُحّل قيده."
            : result.Error;
        return RedirectToAction(nameof(Vouchers));
    }

    /// <summary>
    /// عكس سند قبض/صرف بقيد عكسي كامل (طلب المالك ٢٦ ديسمبر): لا حذف ولا تعديل للسند الأصلي،
    /// يُنشأ قيد عكسي بسبب مكتوب، ويُمنع العكس مرتين، ويُسجَّل في سجل التدقيق بمن عكس ومتى.
    /// </summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReverseVoucher(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new TreasuryService(_db, _clockOf(), _auditLog).ReverseAsync(actor, id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "عُكس السند بقيد عكسي كامل، والأصل محفوظ كما هو."
            : result.Error;
        return RedirectToAction(nameof(Vouchers));
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Voucher(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var m = await new VoucherService(_db, _clockOf(), _auditLog).GetAsync(actor, id, ct);
        if (m is null) return NotFound();
        ViewData["Company"] = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        var box = m.CashBoxId is int b ? await _db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == b, ct) : null;
        ViewData["BoxName"] = box?.Name;
        return View(m);
    }

    private IAppClock _clockOf() => HttpContext.RequestServices.GetRequiredService<IAppClock>();

    [RequireCapability(Capability.ViewTreasury)]
    /// <summary>خزينة الموظفين (طلب المالك ٢٤ ديسمبر): «عند الموظفين» من تقسيم الحركات، ويومية كل موظف.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Holdings(int? holder, string? date, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var rows = await _employeeTreasury.HoldingsAsync(ct);
        var selected = holder ?? rows.FirstOrDefault(r => r.Holding != 0m)?.HolderUserId;
        var day = selected is int id ? await _employeeTreasury.DayAsync(id, date, ct) : null;
        return View(new CodeBus.Web.Models.EmployeeTreasuryViewModel
        {
            Rows = rows,
            Day = day,
            Date = string.IsNullOrWhiteSpace(date) ? Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd") : date!,
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = actor.OfficeId,
            CanDeliver = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            Custody = await new CustodyRegisterService(_db, _clockOf()).RegisterAsync(actor, ct)
        });
    }

    /// <summary>مستند «تسليم نقدية»: صفّان بنفس transferId — خارج من الموظف وداخل للفرع.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Deliver(int holderUserId, int officeId, decimal amount, string? note,
        IFormFile? proof, string? signature, CancellationToken ct)
    {
        // البند ١١ (طلب المالك ٢٦ ديسمبر): إثبات التسليم بصورة أو توقيع، يُحفظ مع الحركة ويُعرض ويُطبع.
        var proofPath = await SaveProofAsync(proof, signature, ct);
        var result = await _employeeTreasury.DeliverAsync(User.ToActor(Machine.Describe(HttpContext)), holderUserId, officeId, amount, note, ct, proofPath);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل تسليم نقدية بإثبات {result.Value} — خرج من الموظف ودخل إلى خزينة الفرع، ومجموع الفرع لم يتغيّر."
            : result.Error;
        return RedirectToAction(nameof(Holdings), new { holder = holderUserId });
    }

    /// <summary>يحفظ صورة الإثبات أو التوقيع المرسوم ويُرجع مسارها النسبي، أو null إن لم يوجد.</summary>
    private async Task<string?> SaveProofAsync(IFormFile? proof, string? signature, CancellationToken ct)
    {
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "proofs");
        System.IO.Directory.CreateDirectory(dir);
        var name = "proof-" + Guid.NewGuid().ToString("N") + ".png";
        var full = System.IO.Path.Combine(dir, name);
        try
        {
            if (!string.IsNullOrWhiteSpace(signature) && signature!.StartsWith("data:image/png;base64,"))
            {
                var bytes = Convert.FromBase64String(signature.Substring("data:image/png;base64,".Length));
                if (bytes.Length > 64) { await System.IO.File.WriteAllBytesAsync(full, bytes, ct); return name; }
            }
            if (proof is not null && proof.Length > 0 && proof.Length <= 8 * 1024 * 1024)
            {
                await using var fs = System.IO.File.Create(full);
                await proof.CopyToAsync(fs, ct);
                return name;
            }
        }
        catch { }
        return null;
    }

    /// <summary>البند ٣٤ (طلب المالك ٢٦ ديسمبر): إيصال تسليم نقدية قابل للطباعة، وفيه الإثبات.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> DeliveryReceipt(string transferId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(transferId)) return NotFound();
        var rows = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.TransferId == transferId)
            .OrderBy(t => t.Direction)
            .ToListAsync(ct);
        if (rows.Count == 0) return NotFound();
        var names = await _db.Users.AsNoTracking().Where(u => rows.Select(r => r.UserId).Contains(u.Id) || rows.Select(r => r.EmployeeId ?? 0).Contains(u.Id))
            .Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
        var offices = await _db.Offices.AsNoTracking().Where(o => rows.Select(r => r.OfficeId ?? 0).Contains(o.Id))
            .Select(o => new { o.Id, o.Name }).ToListAsync(ct);
        ViewData["Rows"] = rows;
        ViewData["Names"] = names.ToDictionary(x => x.Id, x => x.FullName);
        ViewData["Offices"] = offices.ToDictionary(x => x.Id, x => x.Name);
        ViewData["TransferId"] = transferId;
        return View();
    }

    /// <summary>عرض إثبات تسليم — للمسجّلين فقط.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public IActionResult Proof(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || file.Contains("..") || file.Contains('/') || file.Contains('\\')) return NotFound();
        var full = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "proofs", file);
        if (!System.IO.File.Exists(full)) return NotFound();
        return PhysicalFile(full, "image/png");
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(int? officeId, string? date, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;
        ViewData["CanTransfer"] = actor.SeesAllOffices && Permissions.Has(actor.Role, Capability.AddTreasuryEntry);

        var indexModel = new TreasuryViewModel
        {
            Summary = await _treasury.SummaryAsync(effectiveOffice, ct),
            Transactions = await _treasury.RecentAsync(300, effectiveOffice, ct),
            CanAdd = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            ByOffice = actor.SeesAllOffices ? await _treasury.ByOfficeAsync(ct) : Array.Empty<(Office, TreasurySummary)>(),
            CurrentShift = effectiveOffice is not null ? await _shifts.CurrentAsync(effectiveOffice.Value, ct) : null,
            CanManageShift = Permissions.Has(actor.Role, Capability.AddTreasuryEntry) && effectiveOffice is not null
        };
        ViewData["CashBoxList"] = await _boxes.ListAsync(null, false, ct);
        // رصيد أول المدة والتنقل اليومي (القديمة: cashbox — رصيد أول اليوم ووارد/منصرف اليوم).
        var day = DateTime.TryParseExact((date ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var parsedDay) ? parsedDay : Fmt.ToCairo(DateTime.UtcNow).Date;
        var openingKey = SettingsService.CashOpening + (effectiveOffice is null ? "" : ":" + effectiveOffice);
        var opening = decimal.TryParse(await _settings.GetAsync(openingKey, "0", ct), out var op) ? op : 0m;
        var dayStartUtc = Fmt.FromCairo(day.Date);
        var dayEndUtc = Fmt.FromCairo(day.Date.AddDays(1));
        var q = _db.TreasuryTransactions.AsNoTracking().AsQueryable();
        if (effectiveOffice is not null) q = q.Where(t => t.OfficeId == effectiveOffice);
        // SQLite لا يجمع decimal في SQL — نجمع في الذاكرة (حركات يوم واحد أو ما قبله).
        var beforeRows = await q.Where(t => t.OccurredAtUtc < dayStartUtc)
            .Select(t => new { t.Direction, t.Amount }).ToListAsync(ct);
        var dayRows = await q.Where(t => t.OccurredAtUtc >= dayStartUtc && t.OccurredAtUtc < dayEndUtc)
            .Select(t => new { t.Direction, t.Amount }).ToListAsync(ct);
        var beforeIn = beforeRows.Where(r => r.Direction == LedgerDirection.In).Sum(r => r.Amount);
        var beforeOut = beforeRows.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount);
        var dayIn = dayRows.Where(r => r.Direction == LedgerDirection.In).Sum(r => r.Amount);
        var dayOut = dayRows.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount);
        indexModel = new TreasuryViewModel
        {
            Summary = indexModel.Summary,
            Transactions = indexModel.Transactions,
            CanAdd = indexModel.CanAdd,
            Offices = indexModel.Offices,
            OfficeId = indexModel.OfficeId,
            CanChooseOffice = indexModel.CanChooseOffice,
            ByOffice = indexModel.ByOffice,
            CurrentShift = indexModel.CurrentShift,
            CanManageShift = indexModel.CanManageShift,
            Day = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            OpeningBalance = opening,
            DayOpening = opening + beforeIn - beforeOut,
            DayIn = dayIn,
            DayOut = dayOut,
            CanSetOpening = Permissions.Has(actor.Role, Capability.AddTreasuryEntry)
        };

        // «خصومات من محافظ الركاب اليوم» (قرار main ٢٦ ديسمبر): قراءة فقط — الرصيد يُستهلك ولا يظهر كحركة خزينة،
        // فيحتاج المحاسب سطرًا يراه بدل أن يظن مالًا ضائعًا.
        try
        {
            await new CodeBus.Core.Services.WalletService(_db, new CodeBus.Core.Services.AuditService(_db, _clockOf()), _clockOf()).EnsureTablesAsync(ct);
            var dayFrom = dayStartUtc; var dayTo = dayEndUtc;
            var wq = _db.WalletTransactions.AsNoTracking()
                .Where(t => t.Direction == CodeBus.Core.Domain.WalletDirection.Debit
                            && t.Status == CodeBus.Core.Domain.WalletStatus.Approved
                            && t.CreatedAtUtc >= dayFrom && t.CreatedAtUtc < dayTo);
            if (effectiveOffice is not null) wq = wq.Where(t => t.OfficeId == effectiveOffice);
            var wrows = await wq.Select(t => t.Amount).ToListAsync(ct);
            indexModel.WalletDebitsToday = wrows.Sum();
            indexModel.WalletDebitsCount = wrows.Count;
        }
        catch { indexModel.WalletDebitsToday = 0m; indexModel.WalletDebitsCount = 0; }

        if (indexModel.CurrentShift is { } idxShift && effectiveOffice is not null)
        {
            var money = await _shifts.ShiftMoneyAsync(effectiveOffice.Value, idxShift.OpenedAtUtc, idxShift.OpeningFloat, ct);
            indexModel.ShiftIn = money.In; indexModel.ShiftOut = money.Out;
            indexModel.ShiftExpenses = money.Expenses; indexModel.ShiftExpenseCount = money.ExpenseCount; indexModel.ShiftNet = money.Net;
            indexModel.ShiftReceivedFromOffices = money.ReceivedFromOffices;
            indexModel.ShiftReceivedFromEmployees = money.ReceivedFromEmployees;
        }
        return View(indexModel);
    }

    /// <summary>نقدية الشركة الآن: مجموع أرصدة كل خزائن المكاتب (قراءة فقط، تتحدث كل دقيقة في الشاشة).</summary>
    [HttpGet]
    public async Task<IActionResult> CompanyCashJson(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!actor.SeesAllOffices) return Forbid();
        var byOffice = await _treasury.ByOfficeAsync(ct);
        var total = byOffice.Sum(x => x.Summary.Balance);
        var boxes = byOffice.Select(x => new
        {
            office = x.Office.Name,
            balance = decimal.Round(x.Summary.Balance, 2)
        }).OrderByDescending(x => x.balance).ToArray();
        var positive = byOffice.Where(x => x.Summary.Balance > 0).Sum(x => x.Summary.Balance);
        var negative = byOffice.Where(x => x.Summary.Balance < 0).Sum(x => x.Summary.Balance);
        var negativeBoxes = byOffice.Where(x => x.Summary.Balance < 0)
            .Select(x => new { office = x.Office.Name, balance = decimal.Round(x.Summary.Balance, 2) })
            .OrderBy(x => x.balance).ToArray();
        return Json(new
        {
            total = decimal.Round(positive, 2),
            positive = decimal.Round(positive, 2),
            negative = decimal.Round(negative, 2),
            negativeBoxes,
            offices = byOffice.Count,
            at = Fmt.Time12(DateTime.UtcNow),
            boxes
        });
    }

    /// <summary>حفظ رصيد أول المدة للخزينة (القديمة: cashOpenSet).</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetOpening(int officeId, decimal amount, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var key = SettingsService.CashOpening + ":" + officeId;
        var before = await _settings.GetAsync(key, "0", ct);
        await _settings.SetAsync(key, amount.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        _auditLog.Log(actor, "رصيد أول المدة", "treasury", officeId.ToString(),
            $"رصيد أول المدة من {before} إلى {amount}");
        await _db.SaveChangesAsync(ct);
        try
        {
            await _alerts.RaiseAsync("safe", "تغيير رصيد أول المدة (فتح خزنة)",
                $"المكتب #{officeId}: الرصيد من {before} إلى {amount:0.##} — بواسطة {actor.UserName}.",
                actor, "Office", officeId.ToString(), ct);
        }
        catch { /* التنبيه لا يُسقط الحفظ */ }
        TempData["Success"] = "حُفظ رصيد أول المدة.";
        return RedirectToAction(nameof(Index), new { officeId });
    }

    /// <summary>
    /// تنبيه الفرق قبل التقفيل (طلب المالك ٢٧ ديسمبر): إشعار لمكتب الوردية قبل الإقفال.
    /// لا يغيّر رصيدًا ولا يقفل وردية — تنبيه فقط، ويُقيَّد في السجل.
    /// </summary>
    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ShiftNotifyClose(int? officeId, int minutes, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var target = officeId ?? actor.OfficeId;
        if (target is null)
        {
            TempData["Error"] = "اختر المكتب أولًا.";
            return RedirectToAction(nameof(Shift));
        }
        var r = await _shifts.NotifyClosingSoonAsync(target.Value, minutes, actor, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"أُرسل تنبيه للفريق: تقفيل وردية المكتب بعد {Math.Min(Math.Max(minutes, 15), 240)} دقيقة."
            : r.Error;
        return RedirectToAction(nameof(Shift), new { officeId = target });
    }

    /// <summary>شاشة «ورديتي» مستقلة كما في النسخة القديمة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Shift(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // المالك بلا مكتب محدد: نفتح على أول مكتب بدل شاشة بلا إدارة وردية.
        var effectiveOffice = actor.SeesAllOffices
            ? officeId ?? (await _offices.ListAsync(true, ct)).FirstOrDefault()?.Id
            : actor.OfficeId;
        var shiftModel = new TreasuryViewModel
        {
            Summary = await _treasury.SummaryAsync(effectiveOffice, ct),
            Transactions = await _treasury.RecentAsync(50, effectiveOffice, ct),
            CanAdd = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            CurrentShift = effectiveOffice is not null ? await _shifts.CurrentAsync(effectiveOffice.Value, ct) : null,
            CanManageShift = Permissions.Has(actor.Role, Capability.AddTreasuryEntry) && effectiveOffice is not null,
            ShiftHistory = await ShiftHistoryAsync(effectiveOffice, ct)
        };
        shiftModel.MyLastShift = await _shifts.LastClosedForUserAsync(actor.UserId, _clockOf().UtcNow, ct);
        // أمر المالك ٢٥ ديسمبر: مبلغ مسلَّم من الوردية السابقة ينتظر الاستلام بزر واحد.
        ViewData["PendingHandover"] = effectiveOffice is not null ? await _shifts.PendingHandoverAsync(effectiveOffice.Value, ct) : null;
        ViewData["ShiftDepositPhoto"] = shiftModel.CurrentShift is { } cs ? await _shifts.DepositPhotoAsync(cs.Id, ct) : null;
        if (shiftModel.CurrentShift is { } openShift && effectiveOffice is not null)
        {
            var money = await _shifts.ShiftMoneyAsync(effectiveOffice.Value, openShift.OpenedAtUtc, openShift.OpeningFloat, ct);
            shiftModel.ShiftIn = money.In;
            shiftModel.ShiftOut = money.Out;
            shiftModel.ShiftExpenses = money.Expenses;
            shiftModel.ShiftExpenseCount = money.ExpenseCount;
            shiftModel.ShiftNet = money.Net;
            shiftModel.ShiftReceivedFromOffices = money.ReceivedFromOffices;
            shiftModel.ShiftReceivedFromEmployees = money.ReceivedFromEmployees;

            // عدّادي في الوردية: تذاكري أنا من لحظة فتحها (طلب المالك ٢٦ ديسمبر).
            var mine = await _db.Tickets.AsNoTracking()
                .Where(t => t.IssuedByUserId == actor.UserId && t.IssuedAtUtc >= openShift.OpenedAtUtc
                            && t.Status != CodeBus.Core.Domain.TicketStatus.Cancelled)
                .Select(t => new { t.PaidAmount, t.PaidCash }).ToListAsync(ct);
            shiftModel.MyShiftTickets = mine.Count;
            shiftModel.MyShiftCash = mine.Sum(x => x.PaidCash);
            shiftModel.MyShiftTotal = mine.Sum(x => x.PaidAmount);

            // بطاقة «ورديتي الآن» (أمر المالك ٢٨ ديسمبر): الوقت المتبقي يُحسب من مدة الوردية المضبوطة في الإعدادات،
            // وإن لم تُضبط لا يُخترع رقم — تُقال الحقيقة: غير محدد.
            var hoursRaw = await new SettingsService(_db).GetAsync(SettingsService.ShiftHours, "", ct);
            decimal.TryParse(hoursRaw, out var shiftHours);
            ViewData["ShiftHours"] = shiftHours;
            ViewData["ShiftOpenedAt"] = openShift.OpenedAtUtc;
            ViewData["ShiftRemainingMinutes"] = shiftHours > 0
                ? (int)Math.Round((openShift.OpenedAtUtc.AddHours((double)shiftHours) - _clockOf().UtcNow).TotalMinutes)
                : (int?)null;
            ViewData["ShiftElapsedMinutes"] = (int)Math.Max(0, (_clockOf().UtcNow - openShift.OpenedAtUtc).TotalMinutes);
        }
        return View(shiftModel);
    }

    /// <summary>سجل الورديات المقفلة وعدد تذاكر كل وردية (القديمة: سجل الورديات).</summary>
    private async Task<IReadOnlyList<(CodeBus.Core.Services.ShiftService.Shift Shift, int Tickets)>> ShiftHistoryAsync(int? officeId, CancellationToken ct)
    {
        if (officeId is null) return Array.Empty<(CodeBus.Core.Services.ShiftService.Shift, int)>();
        var shifts = await _shifts.HistoryAsync(officeId.Value, 30, ct);
        if (shifts.Count == 0) return Array.Empty<(CodeBus.Core.Services.ShiftService.Shift, int)>();
        var from = shifts.Min(x => x.OpenedAtUtc);
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.OfficeId == officeId.Value && t.IssuedAtUtc >= from)
            .Select(t => new { t.IssuedAtUtc })
            .ToListAsync(ct);
        return shifts.Select(sh =>
        {
            var end = sh.ClosedAtUtc ?? DateTime.UtcNow;
            var count = tickets.Count(t => t.IssuedAtUtc >= sh.OpenedAtUtc && t.IssuedAtUtc <= end);
            return (sh, count);
        }).ToList();
    }

    /// <summary>
    /// استكمال ردّ ناقص على تذكرة ملغاة (عطب الردّ الجزئي — ٢٦ ديسمبر): يردّ الفرق بين ما دُفع فعلًا وما رُدّ،
    /// بحركة خزينة «خارج» على مكتب التحصيل نفسه، مع سطر تدقيق يشرح السبب. لا يمسّ أي حركة قديمة ولا يحذفها.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.CancelTicket)]
    public async Task<IActionResult> RefundRemainder(int ticketId, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer))
        {
            TempData["Error"] = "استكمال الردّ من صلاحية المالك أو المدير فقط.";
            return RedirectToAction(nameof(Vouchers));
        }
        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) { TempData["Error"] = "التذكرة غير موجودة."; return RedirectToAction(nameof(Vouchers)); }
        if (ticket.Status != CodeBus.Core.Domain.TicketStatus.Cancelled)
        {
            TempData["Error"] = "استكمال الردّ للتذاكر الملغاة فقط.";
            return RedirectToAction(nameof(Vouchers));
        }
        var ins = await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == ticketId && m.Direction == CodeBus.Core.Domain.LedgerDirection.In)
            .Select(m => new { m.Amount, m.OfficeId }).ToListAsync(ct);
        var outs = (await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == ticketId && m.Direction == CodeBus.Core.Domain.LedgerDirection.Out)
            .Select(m => m.Amount).ToListAsync(ct)).Sum();
        var paidTotal = ins.Sum(x => x.Amount);
        var remainder = decimal.Round(paidTotal - outs, 2);
        if (remainder <= 0.004m)
        {
            TempData["Error"] = "لا يوجد ناقص على هذه التذكرة — الردّ كامل بالفعل.";
            return RedirectToAction(nameof(Vouchers));
        }
        var officeId = ins.Where(x => x.OfficeId != null).Select(x => x.OfficeId).FirstOrDefault() ?? ticket.OfficeId;
        var now = _clockOf().UtcNow;
        _db.TreasuryTransactions.Add(new CodeBus.Core.Domain.TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = CodeBus.Core.Domain.LedgerDirection.Out,
            Amount = remainder,
            Method = "cash",
            Category = "استكمال ردّ",
            Description = $"استكمال ردّ ناقص — تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber}",
            TripId = ticket.TripId,
            TicketId = ticket.Id,
            UserId = actor.UserId,
            ReferenceNumber = ticket.TicketNumber,
            OfficeId = officeId
        });
        _auditLog.Log(actor, "استكمال ردّ ناقص", "Ticket", ticket.Id.ToString(),
            $"تذكرة {ticket.TicketNumber} — المدفوع فعلًا {Fmt.Money(paidTotal)} والمردود قبل الاستكمال {Fmt.Money(outs)}؛ " +
            $"رُدّ الناقص {Fmt.Money(remainder)} على مكتب #{officeId}؛ السبب: {(string.IsNullOrWhiteSpace(reason) ? "استكمال ردّ نقص بسبب عطب الردّ الجزئي" : reason!.Trim())}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = $"استُكمل الردّ: {Fmt.Money(remainder)} ج.م على التذكرة {ticket.TicketNumber}.";
        return RedirectToAction(nameof(Vouchers));
    }

    /// <summary>كشف وردية للطباعة (القديمة: shReceipt).</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> ShiftReceipt(int id, CancellationToken ct)
    {
        var shift = await _shifts.FindAsync(id, ct);
        if (shift is null) return NotFound();

        // أرقام كشف الإقفال — القديمة: shReceipt (التذاكر، الإجمالي، المدفوع، النقدي، المحفظة، الملغاة، المسترد).
        var rows = await _db.Tickets.AsNoTracking()
            .Where(t => t.OfficeId == shift.OfficeId && t.IssuedAtUtc >= shift.OpenedAtUtc
                        && (shift.ClosedAtUtc == null || t.IssuedAtUtc <= shift.ClosedAtUtc))
            .Select(t => new { t.Price, t.Discount, t.PaidAmount, t.PaidCash, t.PaidWallet, t.PaidInsta, t.PaidSub, t.PayMethod, t.Status })
            .ToListAsync(ct);
        var active = rows.Where(t => t.Status != CodeBus.Core.Domain.TicketStatus.Cancelled).ToList();
        ViewData["FigCount"] = active.Count;
        ViewData["FigGross"] = active.Sum(t => t.Price - t.Discount);
        ViewData["FigPaid"] = active.Sum(t => t.PaidAmount);
        // كل طريقة دفع من خانتها على التذكرة، فالتذكرة الواحدة قد تحمل أكثر من طريقة.
        var legacy = active.Where(t => t.PaidCash == 0 && t.PaidWallet == 0 && t.PaidInsta == 0 && t.PaidSub == 0).ToList();
        ViewData["FigCash"] = active.Sum(t => t.PaidCash)
            + legacy.Where(t => string.IsNullOrEmpty(t.PayMethod) || t.PayMethod == "cash").Sum(t => t.PaidAmount);
        ViewData["FigWallet"] = active.Sum(t => t.PaidWallet) + legacy.Where(t => t.PayMethod == "wallet").Sum(t => t.PaidAmount);
        ViewData["FigInsta"] = active.Sum(t => t.PaidInsta) + legacy.Where(t => t.PayMethod == "insta").Sum(t => t.PaidAmount);
        ViewData["FigSub"] = active.Sum(t => t.PaidSub) + legacy.Where(t => t.PayMethod == "sub").Sum(t => t.PaidAmount);
        ViewData["FigCancelled"] = rows.Count(t => t.Status == CodeBus.Core.Domain.TicketStatus.Cancelled);
        ViewData["FigRefunds"] = rows.Where(t => t.Status == CodeBus.Core.Domain.TicketStatus.Cancelled).Sum(t => t.PaidAmount);
        var (companyName, companyPhone) = await _settings.BrandAsync(ct);
        ViewData["Company"] = companyName;
        ViewData["Phone"] = companyPhone;

        // سطر «المستلم» و«آخر وردية» في الكشف المطبوع (قرار المالك ٢٥ ديسمبر).
        var money = await _shifts.ShiftMoneyAsync(shift.OfficeId, shift.OpenedAtUtc, shift.OpeningFloat, ct);
        ViewData["FigReceivedOffices"] = money.ReceivedFromOffices;
        ViewData["FigReceivedEmployees"] = money.ReceivedFromEmployees;
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["LastShift"] = await _shifts.LastClosedForUserAsync(actor.UserId, shift.OpenedAtUtc, ct);
        // أمر المالك ٢٥ ديسمبر: رقم التسليم يظهر في كشف الورديتين (المسلِّمة والمستلمة).
        ViewData["Handovers"] = await _shifts.HandoversForShiftAsync(shift.Id, ct);
        ViewData["DepositPhoto"] = await _shifts.DepositPhotoAsync(shift.Id, ct);
        return View(shift);
    }

    /// <summary>شاشة «تحويل بين الخزائن» مستقلة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> TransferPage(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["CanTransfer"] = actor.SeesAllOffices && Permissions.Has(actor.Role, Capability.AddTreasuryEntry);
        return View(new TreasuryViewModel
        {
            Offices = await _offices.ListAsync(true, ct),
            CanChooseOffice = actor.SeesAllOffices,
            CanAdd = Permissions.Has(actor.Role, Capability.AddTreasuryEntry)
        });
    }

    /// <summary>فتح وردية بفكة.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenShift(int officeId, decimal openingFloat, CancellationToken ct)
    {
        var result = await _shifts.OpenAsync(officeId, openingFloat, User.ToActor(Machine.Describe(HttpContext)), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم فتح الوردية بفكة {Fmt.Money(openingFloat)}."
            : result.Error;
        return RedirectToAction(nameof(Index), new { officeId });
    }

    /// <summary>إقفال الوردية: يحسب المتوقع والفرق، ويرفض فرقًا بلا سبب.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]


    /// <summary>صورة إيصال الإيداع لوردية — للمالك والمدير والمحاسب (صلاحية الخزينة).</summary>
    [RequireCapability(Capability.ViewTreasury)]
    [HttpGet]
    public async Task<IActionResult> DepositPhoto(int id, CancellationToken ct)
    {
        var name = await _shifts.DepositPhotoAsync(id, ct);
        if (string.IsNullOrWhiteSpace(name)) return NotFound();
        var path = Path.Combine(_env.ContentRootPath, "App_Data", "deposits", name!);
        if (!System.IO.File.Exists(path)) return NotFound();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var mime = ext is ".png" ? "image/png" : ext is ".webp" ? "image/webp" : "image/jpeg";
        return PhysicalFile(path, mime);
    }

    /// <summary>استلام مبلغ تسليم الوردية السابقة: يصبح فكة الوردية المفتوحة، مرة واحدة فقط.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReceiveHandover(int handoverId, int? officeId, string? signatureName, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _shifts.ReceiveHandoverAsync(handoverId, actor, signatureName, Machine.Describe(HttpContext), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم استلام {CodeBus.Core.Services.Fmt.Money(result.Value)} من الوردية السابقة — صارت فكة افتتاحك."
            : result.Error;
        return RedirectToAction(nameof(Shift), new { officeId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseShift(int officeId, decimal declaredCash, string? reason, string? receivedBy, string? notes,
        IFormFile? depositPhoto, string? depositNote, CancellationToken ct)
    {
        // أمر المالك ٢٥ ديسمبر: صورة إيصال الإيداع مع تسليم الوردية (اختيارية، حتى ٤ ميجا).
        string? photoName = null;
        if (depositPhoto is not null && depositPhoto.Length > 0)
        {
            var ext = Path.GetExtension(depositPhoto.FileName).ToLowerInvariant();
            if (depositPhoto.Length > 4 * 1024 * 1024)
            {
                TempData["Error"] = "صورة إيصال الإيداع أكبر من ٤ ميجا — اختر صورة أصغر.";
                return RedirectToAction(nameof(Shift), new { officeId });
            }
            if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            {
                TempData["Error"] = "صيغة صورة الإيصال غير مدعومة — JPG أو PNG.";
                return RedirectToAction(nameof(Shift), new { officeId });
            }
            var dir = Path.Combine(_env.ContentRootPath, "App_Data", "deposits");
            Directory.CreateDirectory(dir);
            photoName = Guid.NewGuid().ToString("N") + ext;
            await using var fs = System.IO.File.Create(Path.Combine(dir, photoName));
            await depositPhoto.CopyToAsync(fs, ct);
        }
        var result = await _shifts.CloseAsync(officeId, declaredCash, reason, receivedBy, notes, User.ToActor(Machine.Describe(HttpContext)), ct,
            photoName, depositNote);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُقفلت الوردية. الفرق النقدي: {Fmt.Money(result.Value)}."
            : result.Error;
        return RedirectToAction(nameof(Index), new { officeId });
    }

    /// <summary>تحويل بين خزينتين (مالك أو محاسب).</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int fromOfficeId, int toOfficeId, decimal cash, decimal wallet, decimal insta, string? description, CancellationToken ct)
    {
        var result = await _treasury.TransferAsync(User.ToActor(Machine.Describe(HttpContext)), fromOfficeId, toOfficeId, cash, wallet, insta, description, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else TempData["Success"] = $"تم تحويل {Fmt.Money(cash + wallet + insta)} بين الخزينتين.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>إلغاء حركة خزينة بقيد عكسي بسبب مكتوب. لا حذف ولا تعديل لمبلغ.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reverse(int id, string? reason, int? officeId, CancellationToken ct)
    {
        var result = await _treasury.ReverseAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else TempData["Success"] = $"أُلغيت الحركة #{id} بقيد عكسي ({Fmt.Int(result.Value)} حركة). لم يُحذف أي سجل.";
        return RedirectToAction(nameof(Index), new { officeId });
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(AddTreasuryEntryViewModel model, int? cashBoxId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var split = model.Cash + model.Wallet + model.Insta;

        // سقف صرف الخزينة (موافقة ثانية): صرف يتجاوز السقف لا يُنفَّذ، بل يصير «طلب صرف» ينتظر اعتماد المدير.
        // السقف إعداد يضبطه المالك؛ صفر أو فارغ = لا سقف (سلوك اليوم حرفيًا).
        if (model.Direction == LedgerDirection.Out)
        {
            var capRaw = await _settings.GetAsync(SettingsService.TreasuryApprovalThreshold, "0", ct);
            var total = split > 0 ? split : model.Amount;
            if (TreasuryApprovalGate.ShouldDefer(capRaw, total))
            {
                {
                    decimal.TryParse(capRaw, out var threshold);
                    var officeForRequest = model.OfficeId ?? actor.OfficeId ?? 0;
                    var req = await _approvals.CreateAsync(actor, "disbursement",
                        string.IsNullOrWhiteSpace(model.Description) ? model.Category : model.Description,
                        total, officeForRequest, model.Category, 1, ct);
                    if (!req.Succeeded)
                    {
                        TempData["Error"] = req.Error;
                        return RedirectToAction(nameof(Index), new { officeId = model.OfficeId });
                    }
                    TempData["Success"] = $"المبلغ {Fmt.Money(total)} يتجاوز سقف الصرف ({Fmt.Money(threshold)}) — صار طلب صرف رقم {req.Value!.Reference} ينتظر اعتماد المدير، ولم يخرج أي مال بعد.";
                    return RedirectToAction(nameof(Index), new { officeId = model.OfficeId });
                }
            }
        }
        // استلام مال (داخل) بثلاث خانات: يُقيَّد كل مبلغ في حسابه؛ وإن لم تُملأ الخانات يبقى المبلغ المفرد.
        var result = split > 0
            ? await _treasury.AddManualEntryAsync(actor, model.Direction, model.Cash, model.Wallet, model.Insta, model.Category, model.Description, model.OfficeId, cashBoxId, ct)
            : await _treasury.AddManualEntryAsync(actor, model.Direction, model.Amount, model.Category, model.Description, model.OfficeId, ct);

        if (!result.Succeeded) TempData["Error"] = result.Error;
        else TempData["Success"] = $"تم تسجيل حركة خزينة بمبلغ {Fmt.Money(split > 0 ? split : model.Amount)}.";

        return RedirectToAction(nameof(Index), new { officeId = model.OfficeId });
    }

    /// <summary>حفظ سقف صرف الخزينة (0 = بلا سقف) — للمالك أو المدير.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveApprovalThreshold(decimal? threshold, CancellationToken ct)
    {
        var value = threshold is > 0 ? threshold.Value : 0m;
        await _settings.SetAsync(SettingsService.TreasuryApprovalThreshold, value.ToString("0.##"), ct);
        TempData["Success"] = value > 0
            ? $"حُفظ سقف الصرف: كل صرف بمبلغ {Fmt.Money(value)} أو أكثر ينتظر اعتماد المدير."
            : "أُلغي سقف الصرف — كل الصرف يُنفَّذ فورًا كما كان.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>إلغاء سجل وردية بقيد عكسي على السجل — لا حذف.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VoidShift(int id, string? reason, int? officeId, CancellationToken ct)
    {
        var result = await _shifts.VoidAsync(id, reason, User.ToActor(Machine.Describe(HttpContext)), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "أُلغي سجل الوردية بقيد عكسي، والسجل باقٍ في الأرشيف."
            : result.Error;
        return RedirectToAction(nameof(Shift), new { officeId });
    }

    /// <summary>تصدير سجل الورديات CSV — نفس ما يُعرض على الشاشة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> ExportShifts(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effective = actor.SeesAllOffices ? officeId : actor.OfficeId;
        if (effective is null) return BadRequest("حدد المكتب أولًا.");
        var rows = await _shifts.HistoryAsync(effective.Value, 200, ct);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("الوردية,المكتب,فتحها,وقت الفتح,الفكة,أقفلها,وقت الإقفال,المتوقع,المُسلَّم,الفرق,استلمها,السبب,ملاحظات,الحالة");
        foreach (var sh in rows)
        {
            sb.AppendLine(string.Join(",",
                sh.Id, Q(sh.OfficeName), Q(sh.UserName), Fmt.DateTime12(sh.OpenedAtUtc),
                N(sh.OpeningFloat), Q(sh.ClosedBy ?? ""), sh.ClosedAtUtc is null ? "—" : Fmt.DateTime12(sh.ClosedAtUtc.Value),
                N(sh.ExpectedCash ?? 0m), N(sh.DeclaredCash ?? 0m), N(sh.Difference ?? 0m),
                Q(sh.ReceivedBy ?? ""), Q(sh.Reason ?? ""), Q(sh.Notes ?? ""), sh.IsVoid ? "ملغاة" : "مقفلة"));
        }
        static string Q(string v) => "\"" + (v ?? string.Empty).Replace("\"", "\"\"") + "\"";
        static string N(decimal v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv; charset=utf-8", $"shifts-{effective}-{DateTime.UtcNow:yyyyMMdd}.csv");
    }
}
