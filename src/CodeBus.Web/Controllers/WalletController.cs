using CodeBus.Web.Infrastructure;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// محفظة الراكب (طلب المالك ٢٦ ديسمبر): شحن نقدي أو بتحويل إنستاباي/محفظة، اعتماد المحاسب،
/// وإيصال شحن. لا خدمة مدفوعة ولا قراءة من أي مزوّد خارجي.
/// </summary>
[Authorize]
public class WalletController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly WalletService _wallets;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public WalletController(CodeBusDbContext db, SettingsService settings, IAppClock clock, AuditService audit)
    {
        _db = db;
        _settings = settings;
        _clock = clock;
        _wallets = new WalletService(db, audit, clock);
    }

    private Actor Actor => User.ToActor(Machine.Describe(HttpContext));

    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Index(string? phone, CancellationToken ct)
    {
        await _wallets.EnsureTablesAsync(ct);
        var actor = Actor;
        var wallet = string.IsNullOrWhiteSpace(phone) ? null : await _wallets.FindAsync(phone, ct);
        var history = wallet is null ? Array.Empty<WalletTransaction>() : await _wallets.HistoryAsync(wallet.Id, ct);
        var pending = await _wallets.PendingAsync(ct);

        ViewData["Phone"] = phone ?? string.Empty;
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        ViewData["CanApprove"] = Permissions.Has(actor.Role, Capability.AddTreasuryEntry);
        // طلب المالك ٢٦ ديسمبر: قائمة اختيار المكتب لصاحب الصلاحية الشاملة أو لمن ليس مرتبطًا بمكتب.
        var canPick = actor.SeesAllOffices || actor.OfficeId is null;
        ViewData["CanPickOffice"] = canPick;
        ViewData["Offices"] = canPick
            ? await _db.Offices.AsNoTracking().Where(o => o.IsActive).OrderBy(o => o.Name)
                .Select(o => new OfficePick(o.Id, o.Name, o.PayToken)).ToListAsync(ct)
            : new List<OfficePick>();
        ViewData["MyOfficeName"] = actor.OfficeId is int myOffice
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == myOffice).Select(o => o.Name).FirstOrDefaultAsync(ct)
            : null;
        return View(new WalletPageModel
        {
            Wallet = wallet,
            Balance = wallet is null ? 0m : await _wallets.BalanceAsync(wallet.Id, ct),
            History = history,
            Pending = pending,
            Phones = await _db.PassengerWallets.AsNoTracking().OrderByDescending(w => w.Id).Take(50).Select(w => w.Phone).ToListAsync(ct)
        });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TopUp(string phone, string? name, decimal amount, int method, string? reference, string? note, CancellationToken ct)
    {
        var actor = Actor;
        var m = method switch
        {
            2 => WalletMethod.InstaPay,
            3 => WalletMethod.EWallet,
            _ => WalletMethod.Cash
        };
        var r = await _wallets.TopUpAsync(actor, phone, name, amount, m, reference, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (r.Value!.Status == WalletStatus.Approved
                ? $"شُحن الرصيد {Fmt.Money(r.Value.Amount)} نقدًا واعتُمد فورًا."
                : $"سُجّل طلب شحن {Fmt.Money(r.Value.Amount)} بتحويل — يبقى معلّقًا حتى يعتمده المحاسب.")
            : r.Error;
        return RedirectToAction(nameof(Index), new { phone });
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(int id, bool approve, string? note, string? phone, CancellationToken ct)
    {
        var actor = Actor;
        var r = approve
            ? await _wallets.ApproveAsync(actor, id, note, ct)
            : await _wallets.RejectAsync(actor, id, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (approve ? "اعتُمد الشحن ودخل الرصيد، وسُجّل في سجل التغيير." : "رُفض الشحن ولم يمسّ الرصيد، وسُجّل السبب.")
            : r.Error;
        return RedirectToAction(nameof(Index), new { phone });
    }

    /// <summary>رصيد الراكب لشاشة البيع (JSON) — تقرأه نافذة الحجز لتعرض «الرصيد المتاح».</summary>
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> BalanceJson(string? phone, CancellationToken ct)
    {
        await _wallets.EnsureTablesAsync(ct);
        var wallet = await _wallets.FindAsync(phone, ct);
        if (wallet is null) return Json(new { found = false, balance = 0m, name = "" });
        return Json(new { found = true, balance = await _wallets.BalanceAsync(wallet.Id, ct), name = wallet.PassengerName });
    }

    /// <summary>إيصال شحن قابل للطباعة (٨٠ مم) — نفس محتوى الإيصال الذي يُرسل PDF.</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Receipt(int id, CancellationToken ct)
    {
        await _wallets.EnsureTablesAsync(ct);
        var tx = await _db.WalletTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tx is null) return NotFound();
        var wallet = await _db.PassengerWallets.AsNoTracking().FirstAsync(w => w.Id == tx.WalletId, ct);
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        return View(new WalletReceiptModel
        {
            Transaction = tx,
            Wallet = wallet,
            Balance = await _wallets.BalanceAsync(wallet.Id, ct)
        });
    }

    /// <summary>إيصال الشحن PDF — ملف وحده، ليُرسل على واتساب بلا أي نص في المحادثة.</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> ReceiptPdf(int id, CancellationToken ct)
    {
        await _wallets.EnsureTablesAsync(ct);
        var tx = await _db.WalletTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tx is null) return NotFound();
        var wallet = await _db.PassengerWallets.AsNoTracking().FirstAsync(w => w.Id == tx.WalletId, ct);
        var companyPhone = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        var status = tx.Status == WalletStatus.Approved ? "معتمد"
            : tx.Status == WalletStatus.Pending ? "معلّق حتى اعتماد المحاسب" : "مرفوض";
        var pdf = CodeBus.Web.Pdf.CodeBusPdf.WalletReceipt(tx.Id, wallet.PassengerName, wallet.Phone,
            WalletService.MethodName(tx.Method), tx.Reference, status, tx.Amount,
            tx.Direction == WalletDirection.Credit, await _wallets.BalanceAsync(wallet.Id, ct),
            tx.CreatedAtUtc, "كود باص", companyPhone);
        return File(pdf, "application/pdf", $"wallet-{tx.Id}.pdf");
    }

    /// <summary>QR لرقم الشركة في إنستاباي/المحفظة — يمسحه الراكب في شاشة الشحن.</summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Qr(CancellationToken ct)
    {
        var phone = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length == 0) digits = "010222201278";
        var png = CodeBus.Web.Pdf.CodeBusPdf.QrPng(digits);
        Response.Headers["Cache-Control"] = "private, max-age=3600";
        return File(png, "image/png");
    }

    /// <summary>
    /// طلب المالك ٢٦ ديسمبر: رمز الدفع الإلكتروني لمكتب الموظف الحالي، أو للمكتب الذي يختاره صاحب
    /// الصلاحية الشاملة/غير المرتبط بمكتب (ويُحفظ اختياره في كوكي الجلسة). وبلا اختيار يعود للرمز القديم.
    /// </summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> QrOffice(int? officeId, CancellationToken ct)
    {
        var actor = Actor;
        int? target = actor.OfficeId;
        if (target is null)
        {
            if (officeId is int chosen) target = chosen;
            else if (int.TryParse(Request.Cookies["walletOffice"], out var fromCookie)) target = fromCookie;
        }
        var office = target is int oid
            ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == oid, ct)
            : null;
        if (office is null || string.IsNullOrWhiteSpace(office.PayToken))
            return await Qr(ct);
        var url = $"{Request.Scheme}://{Request.Host}/pay/{office.PayToken}";
        var png = CodeBus.Web.Pdf.CodeBusPdf.QrPng(url);
        Response.Headers["Cache-Control"] = "private, max-age=60";
        return File(png, "image/png");
    }
}

/// <summary>مكتب في قائمة اختيار رمز الدفع.</summary>
public sealed record OfficePick(int Id, string Name, string? Token);

/// <summary>بيانات شاشة محفظة الراكب.</summary>
public sealed class WalletPageModel
{
    public PassengerWallet? Wallet { get; init; }
    public decimal Balance { get; init; }
    public IReadOnlyList<WalletTransaction> History { get; init; } = Array.Empty<WalletTransaction>();
    public IReadOnlyList<WalletTransaction> Pending { get; init; } = Array.Empty<WalletTransaction>();
    public IReadOnlyList<string> Phones { get; init; } = Array.Empty<string>();
}

/// <summary>بيانات إيصال شحن المحفظة.</summary>
public sealed class WalletReceiptModel
{
    public PassengerWallet Wallet { get; init; } = new();
    public WalletTransaction Transaction { get; init; } = new();
    public decimal Balance { get; init; }
}
