using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// إعدادات النظام التجارية (من شاشات عصب): سجل البنوك · طرق الدفع · فئات العملاء · قوائم الأسعار.
/// إضافة وتعديل وتعطيل فقط، بلا حذف، وبلا أي أثر على التذاكر أو القيود.
/// </summary>
[Authorize]
public class SetupController : Controller
{
    private readonly CatalogService _catalog;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly CodeBus.Core.Services.IAppClock _clock;

    private readonly ItemRefService _itemRefs;

    public SetupController(CatalogService catalog, CodeBus.Core.Data.CodeBusDbContext db, CodeBus.Core.Services.IAppClock clock,
        ItemRefService itemRefs)
    {
        _catalog = catalog;
        _db = db;
        _clock = clock;
        _itemRefs = itemRefs;
    }

    /// <summary>البند ٤٤: قوائم الأصناف المرجعية — تصنيفات وماركات ووحدات قياس وأنواع مخازن.</summary>
    [RequireCapability(Capability.ManageOffices)]
    /// <summary>
    /// مركز الإعدادات (أمر المالك ٢٤ ديسمبر): صفحة واحدة تجمع كل أقسام الإعداد في مكان واحد،
    /// لكل قسم عدّاده ووصفه ورابطه، مع بحث فوري في الأقسام. لا يغيّر أي إعداد بنفسه — يوصّل إليه فقط.
    /// </summary>
    public async Task<IActionResult> Center(CancellationToken ct)
    {
        async Task<int> CountAsync(Func<Task<int>> f)
        {
            try { return await f(); } catch { return 0; }
        }

        var sections = new List<(string Group, string Title, string Desc, string Url, int Count)>
        {
            ("الشركة والنظام", "بيانات الشركة والطباعة", "اسم الشركة والهاتف ونسبة الاسترداد وطابعة التذاكر", "/Settings", 0),
            ("الشركة والنظام", "قوالب الرسائل", "نصوص رسائل التذاكر والواتساب", "/Settings/MessageTemplates", 0),
            ("الشركة والنظام", "إعدادات البيع", "حدود البيع والخزنة وسلوك شاشة البيع", "/Settings/SalesSettings", 0),
            ("الشركة والنظام", "المستخدمون والصلاحيات", "حسابات الدخول وأدوارها", "/Users", await CountAsync(() => _db.Users.CountAsync(ct))),
            ("الشركة والنظام", "المكاتب", "مكاتب البيع ومجموعاتها", "/Offices", await CountAsync(() => _db.Offices.CountAsync(ct))),

            ("المال والخزائن", "الخزائن", "خزائن المكاتب والأرصدة", "/CashBoxes", await CountAsync(() => _db.CashBoxes.CountAsync(ct))),
            ("المال والخزائن", "البنوك", "حسابات البنوك المرتبطة بالدليل", "/Setup/Banks", await CountAsync(() => _db.BankAccounts.CountAsync(ct))),
            ("المال والخزائن", "الشيكات", "شيكات واردة وصادرة وحالاتها", "/Setup/Cheques", await CountAsync(() => _db.Cheques.CountAsync(ct))),
            ("المال والخزائن", "طرق الدفع", "نقدي · محفظة · انستا باي وغيرها", "/Setup/PaymentMethods", await CountAsync(() => _db.PaymentMethods.CountAsync(ct))),
            ("المال والخزائن", "دليل الحسابات وإعداد المحاسبة", "شجرة الحسابات وربط التصنيفات", "/Accounting/Settings", await CountAsync(() => _db.Accounts.CountAsync(ct))),

            ("البيع والعملاء", "فئات العملاء", "تصنيف العملاء ونسب الخصم", "/Setup/CustomerCategories", await CountAsync(() => _db.CustomerCategories.CountAsync(ct))),
            ("البيع والعملاء", "قوائم الأسعار", "قوائم أسعار مرتبطة بفئة أو عميل", "/Setup/PriceLists", await CountAsync(() => _db.PriceLists.CountAsync(ct))),
            ("البيع والعملاء", "مراجع الأصناف", "تصنيفات مرجعية للأصناف وقطع الغيار", "/Setup/ItemRefs", await CountAsync(() => _db.ItemRefs.CountAsync(ct))),

            ("الموظفون", "الموظفون", "ملفات الموظفين والرواتب", "/Employees", await CountAsync(() => _db.Employees.CountAsync(ct))),
            ("الموظفون", "الفرق", "فرق الموظفين ومديروها", "/Teams", await CountAsync(() => _db.Teams.CountAsync(ct))),
            ("الموظفون", "مستندات الموظفين", "العقود والبطاقات وتواريخ انتهائها", "/EmployeeDocs", await CountAsync(() => _db.EmployeeDocuments.CountAsync(ct))),
            ("الموظفون", "تقويم العطلات", "العطلات الرسمية وعطلات الشركة", "/Holidays", await CountAsync(() => _db.Holidays.CountAsync(ct))),
            ("الموظفون", "أجهزة البصمة", "أجهزة الحضور واستيراد بصماتها", "/Fingerprint", await CountAsync(() => _db.FingerprintDevices.CountAsync(ct))),
            ("الموظفون", "الورديات والإجازات", "جدول الورديات وطلبات الإجازة", "/Shifts", 0),

            ("الأسطول والتشغيل", "الحافلات", "بيانات الحافلات والحالة", "/Fleet", await CountAsync(() => _db.Buses.CountAsync(ct))),
            ("الأسطول والتشغيل", "السائقون", "السائقون وبياناتهم", "/Drivers", await CountAsync(() => _db.Drivers.CountAsync(ct))),
            ("الأسطول والتشغيل", "المسارات", "خطوط السير وأسعارها", "/Routes", await CountAsync(() => _db.Routes.CountAsync(ct))),
            ("الأسطول والتشغيل", "الموردون", "الموردون وأرصدتهم", "/Suppliers", await CountAsync(() => _db.Suppliers.CountAsync(ct))),
            ("الأسطول والتشغيل", "قطع الغيار والمخزن", "الأصناف وأرصدتها", "/Parts", await CountAsync(() => _db.Parts.CountAsync(ct)))
        };

        ViewData["Sections"] = sections;
        ViewData["Total"] = sections.Sum(x => x.Count);
        return View();
    }

    public async Task<IActionResult> ItemRefs(string? kind, CancellationToken ct)
    {
        ViewData["Kind"] = ItemRef.Kinds.Contains(kind) ? kind : "category";
        ViewData["CanEdit"] = Permissions.Has(User.ToActor(Machine.Describe(HttpContext)).Role, Capability.ManageOffices);
        return View(await _itemRefs.ListAsync(null, ct));
    }

    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveItemRef(int id, string? kind, string? name, string? note, string? isActive, CancellationToken ct)
    {
        var result = await _itemRefs.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, kind, name, note,
            isActive is null ? null : isActive == "1", ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُفظ {ItemRef.KindName(result.Value!.Kind)} «{result.Value.Name}»."
            : result.Error;
        return RedirectToAction(nameof(ItemRefs), new { kind });
    }

    private void Common(Actor actor)
    {
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageOffices);
    }

    [HttpGet]
    public async Task<IActionResult> Banks(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        Common(actor);
        ViewData["Accounts"] = await _db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);
        return View(await _catalog.BanksAsync(ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveBank(int id, string name, string? accountNumber, string? accountCode, string? notes, CancellationToken ct)
    {
        var result = await _catalog.SaveBankAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, accountNumber, accountCode, notes, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم حفظ البنك." : result.Error;
        return RedirectToAction(nameof(Banks));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleBank(int id, CancellationToken ct)
    {
        var result = await _catalog.ToggleBankAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تغيير حالة البنك." : result.Error;
        return RedirectToAction(nameof(Banks));
    }

    // ===== البند ٢٦: الشيكات الواردة والصادرة وتحصيلها =====

    [HttpGet]
    public async Task<IActionResult> Cheques(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        Common(actor);
        ViewData["Banks"] = await _catalog.BanksAsync(ct);
        ViewData["Boxes"] = OfficeOrdering.SortBoxes(await _db.CashBoxes.AsNoTracking().Where(b => b.IsActive).ToListAsync(ct), await _db.Offices.AsNoTracking().ToListAsync(ct));
        var svc = new ChequeService(_db, _clock, new AuditService(_db, _clock));
        return View(await svc.ListAsync(actor, ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCheque(ChequeService.ChequeInput model, CancellationToken ct)
    {
        var result = await new ChequeService(_db, _clock, new AuditService(_db, _clock))
            .CreateAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل شيك {Cheque.DirectionName(result.Value!.Direction)} رقم {result.Value.Number}."
            : result.Error;
        return RedirectToAction(nameof(Cheques));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChequeStatus(int id, int status, int? cashBoxId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new ChequeService(_db, _clock, new AuditService(_db, _clock));
        // التحصيل يحتاج خزنة يختارها المستخدم (قرار المالك ٢٥ ديسمبر) فيُقبض/يُصرف على خزنتها بقيدها.
        var result = status == (int)CodeBus.Core.Domain.ChequeStatus.Collected
            ? (cashBoxId is int boxId && boxId > 0
                ? await svc.CollectAsync(actor, id, boxId, ct)
                : OperationResult<Cheque>.Fail("اختر الخزنة التي يُحصَّل فيها الشيك.", "cash_box_required"))
            : await svc.SetStatusAsync(actor, id, status, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (status == (int)CodeBus.Core.Domain.ChequeStatus.Collected
                ? $"حُصّل الشيك على الخزنة ورُحّل قيده: {Cheque.StatusName(result.Value!.Status)}."
                : $"حالة الشيك الآن: {Cheque.StatusName(result.Value!.Status)}.")
            : result.Error;
        return RedirectToAction(nameof(Cheques));
    }

    /// <summary>تحصيل بنكي للشيك الوارد (قرار المالك ٢٥ ديسمبر): مدين 1020 / دائن 1100، بلا خزنة.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChequeCollectBank(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new ChequeService(_db, _clock, new AuditService(_db, _clock));
        var result = await svc.CollectToBankAsync(actor, id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "حُصّل الشيك بنكيًا ورُحّل قيده: مدين 1020 بنك / دائن 1100."
            : result.Error;
        return RedirectToAction(nameof(Cheques));
    }

    [HttpGet]
    public async Task<IActionResult> PaymentMethods(CancellationToken ct)
    {
        Common(User.ToActor(Machine.Describe(HttpContext)));
        ViewData["BaseKinds"] = CatalogService.BaseKinds;
        return View(await _catalog.PaymentMethodsAsync(ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePaymentMethod(int id, string name, string baseKind, CancellationToken ct)
    {
        var result = await _catalog.SavePaymentMethodAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, baseKind, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم حفظ طريقة الدفع." : result.Error;
        return RedirectToAction(nameof(PaymentMethods));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TogglePaymentMethod(int id, CancellationToken ct)
    {
        var result = await _catalog.TogglePaymentMethodAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تغيير حالة الطريقة." : result.Error;
        return RedirectToAction(nameof(PaymentMethods));
    }

    [HttpGet]
    public async Task<IActionResult> CustomerCategories(CancellationToken ct)
    {
        Common(User.ToActor(Machine.Describe(HttpContext)));
        return View(await _catalog.CategoriesAsync(ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCategory(int id, string name, decimal discountPercent, CancellationToken ct)
    {
        var result = await _catalog.SaveCategoryAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, discountPercent, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم حفظ فئة العملاء." : result.Error;
        return RedirectToAction(nameof(CustomerCategories));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleCategory(int id, CancellationToken ct)
    {
        var result = await _catalog.ToggleCategoryAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تغيير حالة الفئة." : result.Error;
        return RedirectToAction(nameof(CustomerCategories));
    }

    [HttpGet]
    public async Task<IActionResult> PriceLists(CancellationToken ct)
    {
        Common(User.ToActor(Machine.Describe(HttpContext)));
        ViewData["Categories"] = await _catalog.CategoriesAsync(ct);
        ViewData["Customers"] = await _db.Customers.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.FullName).Take(300)
            .Select(c => new { c.Id, c.FullName, c.Phone }).ToListAsync(ct);
        return View(await _catalog.PriceListsAsync(ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePriceList(int id, string name, int? categoryId, int? customerId, decimal discountPercent, CancellationToken ct)
    {
        var result = await _catalog.SavePriceListAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, categoryId, customerId, discountPercent, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم حفظ قائمة الأسعار." : result.Error;
        return RedirectToAction(nameof(PriceLists));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TogglePriceList(int id, CancellationToken ct)
    {
        var result = await _catalog.TogglePriceListAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تغيير حالة القائمة." : result.Error;
        return RedirectToAction(nameof(PriceLists));
    }
}
