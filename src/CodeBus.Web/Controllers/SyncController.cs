using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>بصمة التغيير العامة — كل شاشة مفتوحة تسأل عنها كل ثانية فتعرف أن البيانات تغيّرت (طلب المالك: نفس الثانية).</summary>
[Authorize]
public class SyncController : Controller
{
    [HttpGet]
    public IActionResult Revision()
        => Json(new { rev = CodeBus.Core.Data.CodeBusDbContext.Revision, at = DateTime.UtcNow });
}
