using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// لوحة مقارنة المكاتب (أمر المالك ٢٦ ديسمبر — الفكرة ٥ من ست): إيراد الفترة، الإشغال، والمتبقي على الركاب،
/// لكل مكتب، مرتّبة، مع تصفية بالمجموعة والتاريخ. قراءة فقط.
/// </summary>
[Authorize]
public class OfficeBoardController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public OfficeBoardController(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(string? from, string? to, string? group, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var board = await new OfficeBoardService(_db, _clock).BuildAsync(from, to, group, ct);
        // المكتب لا يرى إلا سطره؛ المالك والمدير يريان الكل
        var rows = actor.SeesAllOffices ? board.Rows : board.Rows.Where(r => r.OfficeId == actor.OfficeId).ToList();
        ViewData["Board"] = new OfficeBoardService.Board(board.FromUtc, board.ToUtc, board.Group, rows);
        ViewData["From"] = Fmt.ToCairo(board.FromUtc).ToString("yyyy-MM-dd");
        ViewData["To"] = Fmt.ToCairo(board.ToUtc.AddMinutes(-1)).ToString("yyyy-MM-dd");
        ViewData["Group"] = group;
        ViewData["SeesAll"] = actor.SeesAllOffices;
        return View();
    }
}
