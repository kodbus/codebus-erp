using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// الدردشة العامة (طلب المالك ٢٨ ديسمبر): غرفة واحدة لكل من يدخل بحساب.
/// النص فقط، والتحديث دوري كل ثانيتين من مصدر واحد، والحذف يبقي الأثر «حُذفت».
/// لا قراءة ولا كتابة من خارج البرنامج: كل المسارات تتطلب حسابًا مسجلًا.
/// </summary>
[Authorize]
public class ChatController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public ChatController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    private ChatService Svc() => new(_db, _clock, _audit);

    [HttpGet]
    public async Task<IActionResult> Index(string? room, string? q, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var rooms = await Svc().RoomsForAsync(actor, ct);
        var key = ChatService.Normalize(room);
        if (rooms.All(r => r.Key != key)) key = ChatService.General;
        var rows = await Svc().ListAsync(actor, key, 300, q, ct);
        await Svc().MarkReadAsync(actor, key, null, ct);
        ViewData["Search"] = q ?? "";
        ViewData["Rooms"] = rooms;
        ViewData["Room"] = key;
        ViewData["RoomName"] = ChatService.RoomName(key);
        return View(rows);
    }

    [HttpGet]
    public async Task<IActionResult> Feed(string? room, int after = 0, string? q = null, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var key = ChatService.Normalize(room);
        var rows = after > 0 ? await Svc().SinceAsync(actor, key, after, ct) : await Svc().ListAsync(actor, key, 300, q, ct);
        if (rows.Count > 0) await Svc().MarkReadAsync(actor, key, null, ct);
        return Json(new
        {
            rows = rows.Select(r => new { r.Id, r.Author, r.Office, at = Fmt.DateTime12(r.AtUtc), day = Fmt.Date(r.AtUtc), r.Body, r.Deleted, r.Mine, r.CanDelete }),
            unread = await Svc().UnreadAsync(actor, key, ct),
            me = actor.UserName
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(string? room, string? body, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().SendAsync(actor, ChatService.Normalize(room), body, ct);
        if (Request.Headers["X-Requested-With"] == "fetch")
            return Json(new { ok = r.Succeeded, error = r.Succeeded ? null : r.Error, id = r.Succeeded ? r.Value : 0 });
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "أُرسلت الرسالة." : r.Error;
        return RedirectToAction(nameof(Index), new { room });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().DeleteAsync(actor, id, ct);
        if (Request.Headers["X-Requested-With"] == "fetch")
            return Json(new { ok = r.Succeeded, error = r.Succeeded ? null : r.Error });
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "حُذفت الرسالة (وبقيت علامتها في الشاشة)." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Unread(CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var rooms = await Svc().RoomsForAsync(actor, ct);
        return Json(new { unread = rooms.Sum(r => r.Unread), rooms = rooms.Select(r => new { r.Key, r.Name, r.Unread }) });
    }

    /// <summary>
    /// تنبيه بتروآب من شاشة الدردشة (أمر المالك ٣٠ ديسمبر): نص جاهز فيه الرصيد الرئيسي والإجمالي
    /// ووقت آخر قراءة، ويُرسله الموظف لكل مدير بزر واتساب. لا إرسال تلقائي ولا إنذار.
    /// </summary>
    public async Task<IActionResult> PetroAlert(CancellationToken ct)
    {
        var managers = await _db.Users.AsNoTracking()
            .Where(u => u.Role == Role.Manager && u.IsActive)
            .OrderBy(u => u.FullName).ToListAsync(ct);
        ViewData["Message"] = await new PetroAppBalanceService(_db, _clock).MessageAsync(ct);
        ViewData["Snapshot"] = await new PetroAppBalanceService(_db, _clock).SnapshotAsync(ct);
        ViewData["Threshold"] = await new PetroAppBalanceService(_db, _clock).ThresholdAsync(ct);
        return View(managers);
    }
}
