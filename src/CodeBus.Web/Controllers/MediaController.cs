using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تقديم صور الواجهة من wwwroot/img عبر مسار ديناميكي.
/// السبب: الاستضافة لا تُظهر الملفات الساكنة المرفوعة حديثًا عبر FTP (كاش IIS) فترد ٤٠٤،
/// وهذا المسار يقرأ الملف من القرص فيعمل فورًا.
/// </summary>
[AllowAnonymous]
public class MediaController : Controller
{
    private static readonly string[] Allowed = { ".png", ".jpg", ".jpeg", ".svg", ".ico", ".webp" };
    private readonly IWebHostEnvironment _env;

    public MediaController(IWebHostEnvironment env) => _env = env;

    [HttpGet("/media/img/{name}")]
    [ResponseCache(Duration = 86400, Location = ResponseCacheLocation.Any)]
    public IActionResult Img(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains("..") || name.Contains('/') || name.Contains('\\')) return NotFound();
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!Allowed.Contains(ext)) return NotFound();
        var path = Path.Combine(_env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot"), "img", name);
        if (!System.IO.File.Exists(path)) return NotFound();
        var type = ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".svg" => "image/svg+xml",
            ".ico" => "image/x-icon",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };
        return PhysicalFile(path, type);
    }
}
