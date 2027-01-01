using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// مزامنة الحجوزات التي جرت على جهاز الموظف بلا اتصال (مواصفة المالك ٢٦ ديسمبر).
/// الطابور على الجهاز، والسيرفر يعيد فحص المقعد: حرّ ⇒ يُصدر بتوقيته الأصلي، محجوز ⇒ يُحفظ معلّقًا للمراجعة.
/// </summary>
[Authorize]
[Route("Offline")]
public class OfflineController : Controller
{
    private readonly OfflineQueueService _queue;

    public OfflineController(OfflineQueueService queue) => _queue = queue;

    public sealed class SyncRequest
    {
        public List<OfflineTicket> Items { get; set; } = new();
    }

    [HttpPost("Sync")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Sync([FromBody] SyncRequest request, CancellationToken ct)
    {
        if (request?.Items is null || request.Items.Count == 0)
            return Json(new { ok = true, results = Array.Empty<object>() });
        if (request.Items.Count > 200)
            return BadRequest(new { ok = false, error = "عدد الحجوزات في الدفعة أكبر من المسموح (٢٠٠)." });

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var results = await _queue.SyncAsync(actor, request.Items, ct);
        return Json(new { ok = true, results });
    }
}
