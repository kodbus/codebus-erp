using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>المحاسبة: ميزان المراجعة، مطابقة الخزينة، دفتر اليومية، وقفل الفترة.</summary>
[Authorize]
public class AccountingController : Controller
{
    private readonly AccountingService _accounting;
    private readonly TreasuryPostingService _posting;
    private readonly OfficeService _offices;
    private readonly AccountService _accounts;
    private readonly SettingsService _settings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly FinancialStatementsService _statements;
    private readonly FiscalYearService _fiscal;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AccountingController(AccountingService accounting, OfficeService offices, AccountService accounts,
        SettingsService settings, CodeBus.Core.Data.CodeBusDbContext db,
        TreasuryPostingService posting, FinancialStatementsService statements, FiscalYearService fiscal, IAppClock clock)
    {
        _accounting = accounting;
        _statements = statements;
        _fiscal = fiscal;
        _clock = clock;
        _posting = posting;
        _offices = offices;
        _accounts = accounts;
        _settings = settings;
        _db = db;
        _audit = new AuditService(db, clock);
    }

    private IAppClock _clockOf() => _clock;

    /// <summary>دليل الحسابات: القائمة والإضافة والتعديل والحذف وإضافة الدليل الجاهز — كما في القديمة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    [HttpGet]
    public async Task<IActionResult> Accounts(int? edit, CancellationToken ct)
    {
        var list = await _accounts.ListAsync(ct);
        // أكواد خزائن المكاتب (1010-NN) تُولَّد من المكاتب ولا صفوف لها في الدليل — تُعرض هنا للقراءة
        // حتى لا يقول المالك «القيود تستخدم أكوادًا ليست في الدليل» (أمره ٢٧ ديسمبر).
        var officeCash = await _accounting.OfficeCashAccountsAsync(includeInactive: true, ct);
        ViewData["OfficeCash"] = officeCash;
        return View(new AccountsViewModel
        {
            Accounts = list,
            Edit = edit is > 0 ? list.FirstOrDefault(a => a.Id == edit) : null
        });
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AccountSave(int? id, string code, string name, string type, string nature, CancellationToken ct)
    {
        var result = await _accounts.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, code, name, type, nature, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظ الحساب." : result.Error;
        return RedirectToAction(nameof(Accounts));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AccountDelete(int id, CancellationToken ct)
    {
        var result = await _accounts.DeleteAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُذف الحساب." : result.Error;
        return RedirectToAction(nameof(Accounts));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AccountSeed(CancellationToken ct)
    {
        var result = await _accounts.SeedAsync(User.ToActor(Machine.Describe(HttpContext)), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (result.Value > 0 ? $"أُضيف الدليل الجاهز ({result.Value} حسابًا)." : "كل حسابات الدليل موجودة بالفعل — لم يُضف شيء ولم يُمحَ أي تعديل.")
            : result.Error;
        return RedirectToAction(nameof(Accounts));
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;

        return View(new AccountingViewModel
        {
            TrialBalance = await _accounting.TrialBalanceAsync(ct),
            Reconciliation = await _accounting.ReconcileAsync(effectiveOffice, ct),
            Entries = await FilterTestEntriesAsync(await _accounting.RecentAsync(150, ct), ct),
            LockDate = await _accounting.LockDateAsync(ct),
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            CanAdd = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            CanLock = Permissions.Has(actor.Role, Capability.ManageUsers)
        });
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    private async Task<AccountingViewModel> BuildAsync(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var trace = actor.Role == CodeBus.Core.Domain.Role.Owner && Request.Query["trace"] == "1";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var steps = new List<string>();
        var tb = await _accounting.TrialBalanceAsync(ct);
        if (trace) { steps.Add("trial=" + sw.ElapsedMilliseconds); sw.Restart(); }
        var rec = await _accounting.ReconcileAsync(officeId, ct);
        if (trace) { steps.Add("reconcile=" + sw.ElapsedMilliseconds); sw.Restart(); }
        var entries = await _accounting.RecentAsync(100, ct);
        if (trace) { steps.Add("recent=" + sw.ElapsedMilliseconds); sw.Restart(); }
        var lockDate = await _accounting.LockDateAsync(ct);
        if (trace) { steps.Add("lock=" + sw.ElapsedMilliseconds); sw.Restart(); }
        var offices = await _offices.ListAsync(true, ct);
        if (trace)
        {
            steps.Add("offices=" + sw.ElapsedMilliseconds);
            steps.Add("recentDetail[" + (_accounting.LastRecentTrace ?? "-") + "]");
            Response.Headers["X-Acc-Steps"] = string.Join(";", steps);
        }
        return new AccountingViewModel
        {
            TrialBalance = tb,
            Reconciliation = rec,
            Entries = entries,
            LockDate = lockDate,
            Offices = offices,
            OfficeId = officeId,
            CanChooseOffice = actor.SeesAllOffices,
            CanAdd = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            CanLock = Permissions.Has(actor.Role, Capability.ManageUsers)
        };
    }

    /// <summary>«ترحيل الناقص الآن»: ترحيل كل حركة خزينة لم تُرحَّل بعد إلى اليومية — بلا ازدواج.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> PostMissing(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var count = await _posting.PostPendingAsync(actor, ct);
        TempData[count > 0 ? "Success" : "Info"] = count > 0
            ? $"رُحّلت {Fmt.Int(count)} حركة خزينة ناقصة إلى قيود اليومية."
            : "لا توجد حركات خزينة ناقصة الترحيل.";
        return RedirectToAction(nameof(Ledger), new { officeId });
    }

    /// <summary>
    /// تصحيح نسبة ردّ إلى خزينة مكتب البيع — للمالك وحده.
    /// لا يعدّل قيدًا قائمًا ولا تاريخه: عكس صريح على الخزينة الخطأ ثم إعادة تسجيل على الخزينة الصحيحة بتاريخ اليوم.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FixRefundCashbox(string? originalReference, string? targetAccount, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "تصحيح الخزينة للمالك وحده.";
            return RedirectToAction(nameof(Ledger), new { account = targetAccount });
        }
        var res = await _accounting.CorrectRefundCashboxAsync(actor, originalReference, targetAccount, reason, ct);
        if (!res.Succeeded) { TempData["Error"] = res.Error; return RedirectToAction(nameof(Ledger), new { account = targetAccount }); }
        var v = res.Value;
        TempData["Success"] = $"تم التصحيح: عكس {v.Reversal} على {v.FromAccount} ثم إعادة تسجيل {v.ReRecord} على {v.ToAccount} بمبلغ {Fmt.Money(v.Amount)}.";
        return RedirectToAction(nameof(Ledger), new { account = targetAccount });
    }

    /// <summary>
    /// القيود التجريبية (أمر المالك ٣٠ ديسمبر): تُوسم «تجريبي» في القائمة، وتُخفى منها إن كان مفتاح
    /// «إظهار القيود التجريبية» مطفأً — **ولا تُحذف ولا يُعدَّل مبلغها**.
    /// </summary>
    private async Task<IReadOnlyList<JournalEntry>> FilterTestEntriesAsync(IReadOnlyList<JournalEntry> entries, CancellationToken ct)
    {
        var show = (await _settings.GetAsync(CodeBus.Core.Services.SettingsService.ShowTestEntries, "0", ct)) == "1";
        var marked = entries.Select(e =>
        {
            var isTest = LooksLikeTest(e.Memo) || LooksLikeTest(e.CreatedBy) || LooksLikeTest(e.SourceId) || LooksLikeTest(e.Reference);
            if (isTest) e.Memo = "【تجريبي】" + (e.Memo ?? "");
            return e;
        }).ToList();
        return show ? marked : marked.Where(e => !e.Memo!.StartsWith("【تجريبي】", StringComparison.Ordinal)).ToList();
    }

    /// <summary>هل النص يشير إلى تجربة/اختبار/فحص؟ (وسم فقط — لا حذف ولا تعديل مبلغ)</summary>
    private static bool LooksLikeTest(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text!;
        return t.Contains("اختبار", StringComparison.Ordinal) || t.Contains("فحص", StringComparison.Ordinal)
            || t.Contains("تجريب", StringComparison.Ordinal) || t.Contains("test", StringComparison.OrdinalIgnoreCase)
            || t.Contains("cbtest", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>عكس قيد بمرجعه — للمالك وحده، بلا تعديل الأصل ولا حذف.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReverseEntry(string? originalReference, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) { TempData["Error"] = "عكس القيد للمالك وحده."; return RedirectToAction(nameof(Index)); }
        var res = await _accounting.ReverseEntryAsync(actor, originalReference, reason, ct);
        TempData[res.Succeeded ? "Success" : "Error"] = res.Succeeded
            ? $"عُكس القيد {originalReference} بقيد {res.Value} — الأصل محفوظ كما هو."
            : res.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>تصحيح مركز تكلفة قيد — للمالك وحده، بلا تعديل الأصل.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FixCostCenter(string? originalReference, string? costCenter, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) { TempData["Error"] = "تصحيح مركز التكلفة للمالك وحده."; return RedirectToAction(nameof(Ledger)); }
        var res = await _accounting.RetagCostCenterAsync(actor, originalReference, costCenter, ct);
        if (!res.Succeeded) { TempData["Error"] = res.Error; return RedirectToAction(nameof(Ledger)); }
        TempData["Success"] = $"تم تصحيح مركز التكلفة: {res.Value.Reference} بمبلغ {Fmt.Money(res.Value.Amount)} على «{res.Value.CostCenter}».";
        return RedirectToAction(nameof(Ledger));
    }

    /// <summary>شاشة «قيود اليومية» مستقلة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Ledger(int? officeId, string? account, CancellationToken ct)
    {
        ViewData["CanFixCashbox"] = User.ToActor(Machine.Describe(HttpContext)).Role == Role.Owner;
        if (!string.IsNullOrWhiteSpace(account))
        {
            var (lines, dr, cr) = await _accounting.AccountLedgerAsync(account!, null, null, ct);
            ViewData["Account"] = account!.Trim();
            ViewData["AccountDebit"] = dr;
            ViewData["AccountCredit"] = cr;
            ViewData["AccountLines"] = lines;
        }
        return View(await BuildAsync(officeId, ct));
    }

    /// <summary>شاشة «خريطة الحسابات» (البند ٦): نوع كل حركة ← طرفا القيد كما تُرحَّل فعلًا.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public IActionResult AccountMap() => View(CodeBus.Core.Services.AccountMapCatalog.All);

    /// <summary>شاشة «الأصول الثابتة والإهلاك» (البند ٨): الأصول ونسب الإهلاك وترحيل الشهر.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Assets(CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.FixedAssetService(_db, new SettingsService(_db), new AuditService(_db, _clock), _clock);
        ViewData["Rates"] = new Dictionary<string, decimal>
        {
            [CodeBus.Core.Domain.FixedAssetCategories.Bus] = await svc.RateAsync(CodeBus.Core.Domain.FixedAssetCategories.Bus, ct),
            [CodeBus.Core.Domain.FixedAssetCategories.Building] = await svc.RateAsync(CodeBus.Core.Domain.FixedAssetCategories.Building, ct),
            [CodeBus.Core.Domain.FixedAssetCategories.Equipment] = await svc.RateAsync(CodeBus.Core.Domain.FixedAssetCategories.Equipment, ct),
            [CodeBus.Core.Domain.FixedAssetCategories.Computer] = await svc.RateAsync(CodeBus.Core.Domain.FixedAssetCategories.Computer, ct)
        };
        return View(await svc.ListAsync(ct));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAssetRates(int bus, int building, int equipment, int computer, CancellationToken ct)
    {
        var settings = new SettingsService(_db);
        await settings.SetAsync(CodeBus.Core.Services.FixedAssetService.RateKey(CodeBus.Core.Domain.FixedAssetCategories.Bus), bus.ToString(), ct);
        await settings.SetAsync(CodeBus.Core.Services.FixedAssetService.RateKey(CodeBus.Core.Domain.FixedAssetCategories.Building), building.ToString(), ct);
        await settings.SetAsync(CodeBus.Core.Services.FixedAssetService.RateKey(CodeBus.Core.Domain.FixedAssetCategories.Equipment), equipment.ToString(), ct);
        await settings.SetAsync(CodeBus.Core.Services.FixedAssetService.RateKey(CodeBus.Core.Domain.FixedAssetCategories.Computer), computer.ToString(), ct);
        TempData["Success"] = "حُفظت نسب الإهلاك.";
        return RedirectToAction(nameof(Assets));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddAsset(string name, string category, decimal cost, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (string.IsNullOrWhiteSpace(name) || cost <= 0)
        {
            TempData["Error"] = "اسم الأصل والتكلفة مطلوبان (التكلفة أكبر من صفر).";
            return RedirectToAction(nameof(Assets));
        }
        _db.Add(new CodeBus.Core.Domain.FixedAsset
        {
            Name = name.Trim(),
            Category = string.IsNullOrWhiteSpace(category) ? CodeBus.Core.Domain.FixedAssetCategories.Bus : category,
            Cost = decimal.Round(cost, 2),
            RegisteredAtUtc = _clock.UtcNow,
            OfficeId = actor.OfficeId ?? 0,
            CreatedByUserId = actor.UserId
        });
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "أُضيف الأصل. الإهلاك يبدأ من هذا الشهر ولا يُحتسب لما قبله.";
        return RedirectToAction(nameof(Assets));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostDepreciation(string month, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new CodeBus.Core.Services.FixedAssetService(_db, new SettingsService(_db), new AuditService(_db, _clock), _clock);
        var result = await svc.PostMonthAsync(actor, month ?? string.Empty, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (result.Value == 0 ? "لا إهلاك مستحق عن هذا الشهر." : $"رُحّل إهلاك {Fmt.Int(result.Value)} أصلًا عن {month}.")
            : result.Error;
        return RedirectToAction(nameof(Assets));
    }

    /// <summary>شاشة «الموازنات التقديرية» (البند ١١): تبدأ فارغة، تُملأ من هنا، وتُقارَن بالمصروف الفعلي.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Budgets(string? month, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.BudgetService(_db, _clock);
        var m = string.IsNullOrWhiteSpace(month) || month.Length != 7
            ? Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM")
            : month;
        ViewData["Month"] = m;
        ViewData["Accounts"] = (await _accounts.ListAsync(ct)).Where(a => a.Type == "exp").OrderBy(a => a.Code).ToList();
        ViewData["Rows"] = await svc.ListAsync(m, ct);
        return View(await svc.CompareAsync(m, ct));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveBudget(string month, string accountCode, decimal planned, string? note, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.BudgetService(_db, _clock);
        var result = await svc.SetAsync(User.ToActor(Machine.Describe(HttpContext)), month ?? string.Empty, accountCode ?? string.Empty, planned, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظت الموازنة." : result.Error;
        return RedirectToAction(nameof(Budgets), new { month });
    }

    /// <summary>شاشة «خطابات الضمان» (البند ١٢): التزام محتمل يبقى حتى يُحرَّر من البنك.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Guarantees(CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.GuaranteeService(_db, _clock);
        ViewData["Outstanding"] = await svc.OutstandingAsync(ct);
        ViewData["Alerts"] = await svc.AlertsAsync(ct);
        ViewData["Today"] = svc.TodayCairo;
        ViewData["Accounts"] = (await _accounts.ListAsync(ct)).OrderBy(a => a.Code).ToList();
        return View(await svc.ListAsync(ct));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddGuarantee(string bank, string number, string? beneficiary, decimal amount,
        string? issuedAt, string? expiresAt, string? accountCode, string? notes, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.GuaranteeService(_db, _clock);
        var issued = DateTime.TryParse(issuedAt, out var i) ? i : svc.TodayCairo;
        var expires = DateTime.TryParse(expiresAt, out var e) ? e : svc.TodayCairo;
        var result = await svc.AddAsync(User.ToActor(Machine.Describe(HttpContext)), bank ?? "", number ?? "",
            beneficiary ?? "", amount, issued, expires, accountCode, notes, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "سُجّل خطاب الضمان." : result.Error;
        return RedirectToAction(nameof(Guarantees));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReleaseGuarantee(int id, string? releasedAt, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.GuaranteeService(_db, _clock);
        var when = DateTime.TryParse(releasedAt, out var d) ? d : (DateTime?)null;
        var result = await svc.ReleaseAsync(User.ToActor(Machine.Describe(HttpContext)), id, when, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تحرير الخطاب — خرج من الالتزامات." : result.Error;
        return RedirectToAction(nameof(Guarantees));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTax(string name, decimal ratePercent, string accountCode, bool isActive, CancellationToken ct)
    {
        var deferred = new CodeBus.Core.Services.DeferredRevenueService(_db, _settings, _clock);
        ViewData["DeferredEnabled"] = await deferred.EnabledAsync(ct);
        ViewData["DeferredPending"] = await deferred.PendingTripsAsync(ct);

        var taxes = new CodeBus.Core.Services.TaxService(_db, _settings, _clock);
        var result = await taxes.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), name ?? "", ratePercent, accountCode ?? "", isActive, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظت الضريبة. لا تُحسب على أي مستند حتى تُفعّل." : result.Error;
        return RedirectToAction(nameof(Settings));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTaxSettings(string? taxNumber, bool ticket, bool shipment, bool invoice, CancellationToken ct)
    {
        var taxes = new CodeBus.Core.Services.TaxService(_db, _settings, _clock);
        await taxes.SetTaxNumberAsync(taxNumber, ct);
        await taxes.SetEnabledAsync("ticket", ticket, ct);
        await taxes.SetEnabledAsync("shipment", shipment, ct);
        await taxes.SetEnabledAsync("invoice", invoice, ct);
        TempData["Success"] = "حُفظت إعدادات الضريبة.";
        return RedirectToAction(nameof(Settings));
    }

    /// <summary>شاشة «ميزان المراجعة» مستقلة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Trial(int? officeId, string? from, string? to, CancellationToken ct)
    {
        var model = await BuildAsync(officeId, ct);
        var toDate = ParseDay(to) ?? DateTime.UtcNow.Date;
        var fromDate = ParseDay(from) ?? toDate.AddDays(-60);
        model.TrialBalance = await _accounting.TrialBalanceRangeAsync(fromDate, toDate.AddDays(1), ct);
        model.TrialFrom = fromDate;
        model.TrialTo = toDate;
        return View(model);
    }

    /// <summary>القوائم المالية (٢٤ ديسمبر): الدخل والميزانية والتدفق النقدي وأعمار الديون — من القيود المرحّلة فقط.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Statements(string? from, string? to, CancellationToken ct)
    {
        var toDate = ParseDay(to) ?? DateTime.UtcNow.Date;
        var fromDate = ParseDay(from) ?? new DateTime(toDate.Year, 1, 1);
        var fromS = fromDate.ToString("yyyy-MM-dd");
        var toExclusive = toDate.AddDays(1).ToString("yyyy-MM-dd");
        var model = new StatementsViewModel
        {
            From = fromDate, To = toDate,
            Income = await _statements.IncomeStatementAsync(fromS, toExclusive, ct),
            Balance = await _statements.BalanceSheetAsync(toDate.ToString("yyyy-MM-dd"), ct),
            Cash = await _statements.CashFlowAsync(fromS, toExclusive, ct),
            Ageing = await _statements.ReceivableAgeingAsync(ct),
            CostCenters = await _statements.CostCentersAsync(fromS, toExclusive, ct)
        };
        return View(model);
    }

    private static DateTime? ParseDay(string? raw)
        => DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? DateTime.SpecifyKind(d.Date, DateTimeKind.Utc) : null;

    /// <summary>شاشة «تقرير المطابقة» مستقلة.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Recon(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effective = actor.SeesAllOffices ? officeId : actor.OfficeId;
        // قياس خطوات الشاشة للمالك وحده عند طلبه (?trace=1): ترويسة X-Recon-Steps، بلا تغيير في الشاشة.
        var trace = actor.Role == CodeBus.Core.Domain.Role.Owner && Request.Query["trace"] == "1";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var steps = new List<string>();

        // شاشة المطابقة لا تعرض ميزان المراجعة ولا آخر القيود ولا تاريخ القفل — فلا تُبنى أصلًا.
        // (كانت تُبنى كاملة قبل كل عرض: ميزان المراجعة يقرأ كل سطور اليومية، وآخر ١٠٠ قيد مع سطورها.)
        var model = new AccountingViewModel
        {
            Reconciliation = await _accounting.ReconcileAsync(officeId, ct),
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = officeId,
            CanChooseOffice = actor.SeesAllOffices,
            CanAdd = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            CanLock = Permissions.Has(actor.Role, Capability.ManageUsers)
        };
        if (trace) { steps.Add("recon=" + sw.ElapsedMilliseconds); sw.Restart(); }

        model.ReconByOffice = await _accounting.ReconcileByOfficeAsync(ct);
        model.ReconBoxTotal = _accounting.BoxTotal;
        model.ReconLedgerTotal = _accounting.LedgerTotal;
        if (trace) { steps.Add("byoffice=" + sw.ElapsedMilliseconds); sw.Restart(); }

        ViewData["Coverage"] = await CodeBus.Core.Services.PostingCoverageService.AuditAsync(_db, ct);
        if (trace) { steps.Add("coverage=" + sw.ElapsedMilliseconds); sw.Restart(); }

        ViewData["Settlements"] = await new ReconSettlementService(_db, _audit, _clock).ListAsync(effective, ct);
        if (trace) { steps.Add("settlements=" + sw.ElapsedMilliseconds); sw.Restart(); }

        ViewData["Accounts"] = AccountService.Seed.Select(a => (a.Code, a.Name)).ToList();
        ViewData["IsOwner"] = actor.Role == CodeBus.Core.Domain.Role.Owner;
        if (trace) Response.Headers["X-Recon-Steps"] = string.Join(";", steps) + ";total=" + sw.ElapsedMilliseconds;
        return View(model);
    }

    /// <summary>طلب تسوية معتمدة لفرق مطابقة (قرار المالك ٢٥ ديسمبر): لا يُرحَّل شيء قبل موافقة المالك.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Settle(int officeId, decimal amount, string? debitAccount, string? creditAccount,
        string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new ReconSettlementService(_db, _audit, _clock)
            .CreateAsync(actor, officeId, amount, debitAccount, creditAccount, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل طلب تسوية {result.Value!.Reference} بمبلغ {Fmt.Money(amount)} — بانتظار موافقة المالك، والفرق يبقى ظاهرًا حتى الاعتماد."
            : result.Error;
        return RedirectToAction(nameof(Recon));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SettleDecide(int id, string? decision, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var approve = string.Equals(decision, "approve", StringComparison.OrdinalIgnoreCase);
        var result = await new ReconSettlementService(_db, _audit, _clock).DecideAsync(actor, id, approve, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (approve ? "اعتُمدت التسوية ورُحّل قيدها." : "رُفضت التسوية، والفرق كما هو.")
            : result.Error;
        return RedirectToAction(nameof(Recon));
    }

    /// <summary>
    /// تسوية فرق نقدية على حساب 1010 بقيد واحد (قرار المالك ٢٦ ديسمبر): مدين 1010 / دائن حساب الفروق،
    /// مع سطر تدقيق واحد يذكر السبب والمبلغ والمنفّذ والوقت ورقم القيد. لا يمسّ أي قيد قديم.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.AddTreasuryEntry)]
    public async Task<IActionResult> SettleCashDifference(decimal amount, string? reason, string? diffAccount, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer))
        {
            TempData["Error"] = "تسوية فرق النقدية من صلاحية المالك أو المدير فقط.";
            return RedirectToAction(nameof(Index));
        }
        if (amount <= 0)
        {
            TempData["Error"] = "المبلغ يجب أن يكون أكبر من صفر.";
            return RedirectToAction(nameof(Index));
        }
        var acc = string.IsNullOrWhiteSpace(diffAccount) ? "5095" : diffAccount!.Trim();
        // إن لم يكن حساب فروق التسوية في الدليل يُنشأ الآن، ويُسجَّل إنشاؤه في التدقيق (قرار المالك ٢٦ ديسمبر).
        var existing = await _accounts.ListAsync(ct);
        if (!existing.Any(a => string.Equals(a.Code, acc, StringComparison.OrdinalIgnoreCase)))
        {
            if (!string.Equals(acc, "5095", StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "الحساب " + acc + " غير موجود في الدليل.";
                return RedirectToAction(nameof(Index));
            }
            var created = await _accounts.SaveAsync(actor, null, "5095", "فروق تسوية نقدية", "exp", "dr", ct);
            if (!created.Succeeded)
            {
                TempData["Error"] = created.Error;
                return RedirectToAction(nameof(Index));
            }
            _audit.Log(actor, "إنشاء حساب فروق تسوية", "Account", "5095",
                "أنشأ حساب 5095 «فروق تسوية نقدية» — نوعه مصروف وطبيعته مدين، لتسوية فرق النقدية على حساب 1010.");
            await _db.SaveChangesAsync(ct);
        }
        var memo = string.IsNullOrWhiteSpace(reason) ? "تسوية فرق نقدية على حساب 1010" : reason!.Trim();
        var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");

        var lines = new List<(string, decimal, decimal, string?)>
        {
            (AccountingService.CashAccount, amount, 0m, memo),
            (acc, 0m, amount, memo)
        };
        var result = await _accounting.AddEntryAsync(actor, today, memo, lines, null, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index));
        }
        var entry = result.Value!;
        _audit.Log(actor, "تسوية فرق نقدية", "JournalEntry", entry.Id.ToString(),
            $"{memo}؛ المبلغ {amount:0.##} ج.م؛ مدين {AccountingService.CashAccount} / دائن {acc}؛ رقم القيد {entry.Reference}؛ بتاريخ {today}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = $"سُجّلت تسوية الفرق {Fmt.Money(amount)} بقيد {entry.Reference}.";
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> AddEntry(string? entryDate, string? memo, string? drAccount, decimal drAmount, string? crAccount, decimal crAmount, int? officeId, CancellationToken ct)
    {
        var lines = new List<(string, decimal, decimal, string?)>
        {
            (drAccount ?? string.Empty, drAmount, 0m, memo),
            (crAccount ?? string.Empty, 0m, crAmount, memo)
        };
        var result = await _accounting.AddEntryAsync(
            User.ToActor(Machine.Describe(HttpContext)), entryDate, memo, lines, officeId, ct);

        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم تسجيل القيد {result.Value!.Reference} بمبلغ {Fmt.Money(drAmount)}."
            : result.Error;

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// قيد يومية مركّب (أمر المالك ٢٩ ديسمبر): أكثر من طرف واحد في كل جهة، للقيود التصحيحية الموثّقة.
    /// يقبل مصفوفات متوازية: account[] · debit[] · credit[]. يرفض غير المتوازن ولا يحذف شيئًا.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddCompoundEntry(string? entryDate, string? memo,
        string[]? account, decimal[]? debit, decimal[]? credit, int? officeId, CancellationToken ct)
    {
        var lines = new List<(string, decimal, decimal, string?)>();
        var n = new[] { account?.Length ?? 0, debit?.Length ?? 0, credit?.Length ?? 0 }.Max();
        for (var i = 0; i < n; i++)
        {
            var acc = (account is not null && i < account.Length ? account[i] : null)?.Trim();
            var dr = debit is not null && i < debit.Length ? debit[i] : 0m;
            var cr = credit is not null && i < credit.Length ? credit[i] : 0m;
            if (string.IsNullOrWhiteSpace(acc) && dr == 0m && cr == 0m) continue;
            if (string.IsNullOrWhiteSpace(acc))
            {
                TempData["Error"] = "سطر بلا حساب — لم يُسجَّل شيء.";
                return RedirectToAction(nameof(Index));
            }
            lines.Add((acc!, dr, cr, memo));
        }
        if (lines.Count < 2 || lines.Sum(l => l.Item2) != lines.Sum(l => l.Item3))
        {
            TempData["Error"] = "القيد المركّب غير متوازن أو أقل من طرفين — لم يُسجَّل شيء.";
            return RedirectToAction(nameof(Index));
        }
        var res = await _accounting.AddEntryAsync(User.ToActor(Machine.Describe(HttpContext)), entryDate, memo, lines, officeId, ct);
        TempData[res.Succeeded ? "Success" : "Error"] = res.Succeeded
            ? $"تم تسجيل القيد {res.Value!.Reference} بـ{lines.Count} طرفًا، بإجمالي {Fmt.Money(lines.Sum(l => l.Item2))}."
            : res.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Lock(string? lockDate, CancellationToken ct)
    {
        var result = await _accounting.SetLockAsync(User.ToActor(Machine.Describe(HttpContext)), lockDate, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (string.IsNullOrWhiteSpace(lockDate) ? "أُلغي قفل الفترة؛ الحسابات مفتوحة." : $"قُفلت الحسابات حتى {lockDate}.")
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>إعداد المحاسبة (accset): بداية الدفاتر، الترحيل، ربط الحسابات، الأرصدة الافتتاحية.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    [HttpGet]
    public async Task<IActionResult> Settings(string? fy, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var accounts = await _accounts.ListAsync(ct);
        var offices = await _offices.ListAsync(true, ct);
        var map = new Dictionary<int, string>();
        foreach (var o in offices) map[o.Id] = await _settings.GetAsync(SettingsService.MapOfficeCash(o.Id), string.Empty, ct);

        var currencies = new CodeBus.Core.Services.CurrencyService(_db, _clock);
        await currencies.EnsureBaseAsync(ct);
        ViewData["Currencies"] = await currencies.ListAsync(ct);

        var taxes = new CodeBus.Core.Services.TaxService(_db, _settings, _clock);
        ViewData["TaxTypes"] = await taxes.ListAsync(ct);
        ViewData["TaxNumber"] = await taxes.TaxNumberAsync(ct);
        ViewData["TaxToggles"] = new Dictionary<string, bool>
        {
            ["ticket"] = await taxes.EnabledForAsync("ticket", ct),
            ["shipment"] = await taxes.EnabledForAsync("shipment", ct),
            ["invoice"] = await taxes.EnabledForAsync("invoice", ct)
        };

        var companies = new CodeBus.Core.Services.CompanyService(_db, _settings, _clock);
        await companies.EnsureBaseAsync(ct);
        ViewData["Companies"] = await companies.ListAsync(ct);
        ViewData["ActiveCompanyId"] = await companies.ActiveCompanyIdAsync(ct);

        var fiscalStart = await _settings.GetAsync(SettingsService.FiscalStartMonth, "1", ct);
        ViewData["FiscalStartMonth"] = int.TryParse(fiscalStart, out var fsm) && fsm >= 1 && fsm <= 12 ? fsm : 1;

        var opening = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == "opening")
            .Select(e => e.Id).FirstOrDefaultAsync(ct);
        decimal od = 0, oc = 0;
        if (opening > 0)
        {
            var lines = await _db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == opening).ToListAsync(ct);
            od = lines.Sum(l => l.Debit);
            oc = lines.Sum(l => l.Credit);
        }

        return View(new AccountingSettingsViewModel
        {
            LockDate = await _accounting.LockDateAsync(ct),
            AutoPost = (await _settings.GetAsync(SettingsService.AccountingAutoPost, "0", ct)) == "1",
            ShowTestEntries = (await _settings.GetAsync(SettingsService.ShowTestEntries, "0", ct)) == "1",
            Cash = await _settings.GetAsync(SettingsService.MapCash, AccountingService.CashAccount, ct),
            Ar = await _settings.GetAsync(SettingsService.MapAr, "1110", ct),
            Revenue = await _settings.GetAsync(SettingsService.MapRevenue, "4010", ct),
            Refund = await _settings.GetAsync(SettingsService.MapRefund, "4020", ct),
            Accounts = accounts,
            Offices = offices,
            OfficeCash = map,
            HasOpening = opening > 0,
            OpeningDebit = od,
            OpeningCredit = oc,
            CanManage = Permissions.Has(actor.Role, Capability.ManageUsers),
            Fiscal = await _fiscal.PreviewAsync(string.IsNullOrWhiteSpace(fy) ? DateTime.UtcNow.AddHours(2).Year.ToString() : fy!, ct)
        });
    }

    /// <summary>
    /// شاشة «السنوات المالية» (أمر المالك ٢٩ ديسمبر: السنة المالية تبدأ ١ يناير وتنتهي ٣١ ديسمبر).
    /// قراءة فقط: تعرض كل سنة من أول قيد حتى السنة القادمة، بنتيجتها وحالتها — ولا تكتب شيئًا.
    /// الإقفال يبقى من زر واحد ينادي CloseYear نفسه (مالك فقط).
    /// </summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> FiscalYears(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var years = await _db.JournalEntries.AsNoTracking()
            .Select(e => e.EntryDate).ToListAsync(ct);
        var parsed = years.Where(d => !string.IsNullOrWhiteSpace(d) && d!.Length >= 4
                                      && int.TryParse(d.Substring(0, 4), out _))
                          .Select(d => int.Parse(d!.Substring(0, 4))).ToList();
        var current = DateTime.UtcNow.AddHours(2).Year;
        var first = parsed.Count > 0 ? Math.Min(parsed.Min(), current) : current;
        var list = new List<CodeBus.Core.Services.FiscalYearService.FiscalYearResult>();
        for (var y = first; y <= current + 1; y++)
            list.Add(await _fiscal.PreviewAsync(y.ToString(), ct));
        return View(new FiscalYearsViewModel
        {
            Years = list,
            LockDate = await _accounting.LockDateAsync(ct),
            CanManage = Permissions.Has(actor.Role, Capability.ManageUsers),
            FirstYear = first,
            CurrentYear = current
        });
    }

    /// <summary>إغلاق السنة المالية: قيد واحد ينقل النتيجة إلى الأرباح المرحّلة ويقفل الدفتر.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseYear(string year, CancellationToken ct)
    {
        var result = await _fiscal.CloseAsync(User.ToActor(Machine.Describe(HttpContext)), (year ?? "").Trim(), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُغلقت سنة {year} بقيد {result.Value!.Reference}، ونُقل الصافي إلى الأرباح المرحّلة. الدفتر مقفول حتى ٣١ ديسمبر {year}."
            : result.Error;
        return RedirectToAction(nameof(Settings), new { fy = year });
    }

    /// <summary>البند ٦٠: تفعيل/إطفاء احتساب إيراد التذاكر عند قيام الرحلة (مطفأ افتراضيًا).</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDeferredRevenue(bool enabled, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.DeferredRevenueService(_db, _settings, _clock);
        await svc.SetEnabledAsync(enabled, ct);
        TempData["Success"] = enabled
            ? "فُعّل احتساب إيراد التذاكر عند قيام الرحلة — وأُضيف الحساب 2030 إلى الدليل."
            : "أُطفئ الاحتساب — بيع التذكرة يقيّد الإيراد فورًا على 4010 كما كان.";
        return RedirectToAction(nameof(Settings));
    }

    /// <summary>البند ٦٠: ترحيل إيراد الرحلات التي قامت من 2030 إلى 4010 بمركز تكلفة الحافلة.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecognizeDeferredRevenue(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new CodeBus.Core.Services.DeferredRevenueService(_db, _settings, _clock);
        var r = await svc.RecognizeDepartedAsync(actor.UserName, ct);
        TempData[r.Entries > 0 ? "Success" : "Error"] = r.Entries > 0
            ? $"رُحّل إيراد {r.Entries} رحلة بإجمالي {r.Total:0.00}."
            : "لا رحلات قامت وفيها مبالغ تحتاج ترحيلًا.";
        return RedirectToAction(nameof(Settings));
    }

    /// <summary>حفظ بداية الدفاتر وحالة الترحيل وربط الحسابات.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSettings(string? lockDate, string? autoPost, string? showTest, string? cash,
        string? ar, string? rev, string? refund, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var lockResult = await _accounting.SetLockAsync(actor, lockDate, ct);
        if (!lockResult.Succeeded)
        {
            TempData["Error"] = lockResult.Error;
            return RedirectToAction(nameof(Settings));
        }
        await _settings.SetAsync(SettingsService.AccountingAutoPost, autoPost == "1" ? "1" : "0", ct);
        await _settings.SetAsync(SettingsService.ShowTestEntries, showTest == "1" ? "1" : "0", ct);
        if (!string.IsNullOrWhiteSpace(cash)) await _settings.SetAsync(SettingsService.MapCash, cash!.Trim(), ct);
        if (!string.IsNullOrWhiteSpace(ar)) await _settings.SetAsync(SettingsService.MapAr, ar!.Trim(), ct);
        if (!string.IsNullOrWhiteSpace(rev)) await _settings.SetAsync(SettingsService.MapRevenue, rev!.Trim(), ct);
        if (!string.IsNullOrWhiteSpace(refund)) await _settings.SetAsync(SettingsService.MapRefund, refund!.Trim(), ct);
        foreach (var key in Request.Form.Keys.Where(k => k.StartsWith("office_", StringComparison.Ordinal)))
        {
            if (!int.TryParse(key[7..], out var officeId)) continue;
            await _settings.SetAsync(SettingsService.MapOfficeCash(officeId), Request.Form[key].ToString().Trim(), ct);
        }
        TempData["Success"] = "حُفظ إعداد المحاسبة.";
        return RedirectToAction(nameof(Settings));
    }

    /// <summary>ترحيل الأرصدة الافتتاحية مرة واحدة كقيد متوازن.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostOpening(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var exists = await _db.JournalEntries.AsNoTracking().AnyAsync(e => e.SourceType == "opening", ct);
        if (exists)
        {
            TempData["Error"] = "الأرصدة الافتتاحية رُحّلت من قبل — لا تُرحّل مرتين.";
            return RedirectToAction(nameof(Settings));
        }

        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>();
        foreach (var key in Request.Form.Keys)
        {
            if (!key.StartsWith("dr_", StringComparison.Ordinal) && !key.StartsWith("cr_", StringComparison.Ordinal)) continue;
            var code = key[3..];
            var raw = Request.Form[key].ToString();
            if (!decimal.TryParse(raw, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0) continue;
            lines.Add(key.StartsWith("dr_", StringComparison.Ordinal)
                ? (code, value, 0m, (string?)null)
                : (code, 0m, value, (string?)null));
        }
        if (lines.Count < 2)
        {
            TempData["Error"] = "أدخل أرصدة افتتاحية في حسابين على الأقل.";
            return RedirectToAction(nameof(Settings));
        }

        var result = await _accounting.AddEntryAsync(actor, null, "أرصدة افتتاحية", lines, null, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Settings));
        }
        if (result.Value is not null)
        {
            result.Value.SourceType = "opening";
            await _db.SaveChangesAsync(ct);
        }
        TempData["Success"] = "رُحّلت الأرصدة الافتتاحية.";
        return RedirectToAction(nameof(Settings));
    }

    /// <summary>حفظ شهر بداية السنة المالية — تقارير «بالسنة» تتبعه.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFiscalStart(int fiscalStartMonth, CancellationToken ct)
    {
        if (fiscalStartMonth < 1 || fiscalStartMonth > 12)
        {
            TempData["Error"] = "شهر بداية السنة المالية يجب أن يكون بين 1 و12.";
            return RedirectToAction(nameof(Settings));
        }
        await _settings.SetAsync(SettingsService.FiscalStartMonth, fiscalStartMonth.ToString(), ct);
        TempData["Success"] = $"حُفظ شهر بداية السنة المالية: {fiscalStartMonth}. التقارير «بالسنة» تتبعه من الآن.";
        return RedirectToAction(nameof(Settings));
    }
}
