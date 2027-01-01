using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// خريطة البرنامج (أمر المالك ٢٩ ديسمبر): صفحة واحدة تعرض كل شاشات البرنامج وأزرارها ووظائفها.
/// تُبنى من `wwwroot/registry/map.json` الذي يُنتجه زاحف آلي قبل كل نشرة — فلا تصبح قديمة مع أي إضافة.
/// متاحة للمالك والمدير فقط.
/// </summary>
[Authorize(Roles = "Owner,Manager,Trainer")]
public class MapController : Controller
{
    private readonly IWebHostEnvironment _env;
    public MapController(IWebHostEnvironment env) => _env = env;

    public sealed record MapScreen(string Label, string Href, int Status, string Title,
        List<string> Buttons, int Tables, int Forms, string? Error);
    public sealed record MapFile(string GeneratedUtc, List<MapScreen> Screens);

    public IActionResult Index(string? q = null)
    {
        var path = Path.Combine(_env.WebRootPath, "registry", "map.json");
        MapFile? file = null; string? error = null;
        try
        {
            if (System.IO.File.Exists(path))
                file = JsonSerializer.Deserialize<MapFile>(System.IO.File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            else error = "ملف الخريطة غير موجود: wwwroot/registry/map.json";
        }
        catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }

        var screens = file?.Screens ?? new List<MapScreen>();
        if (!string.IsNullOrWhiteSpace(q))
            screens = screens.Where(s => (s.Label + " " + s.Title + " " + string.Join(" ", s.Buttons))
                .Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        ViewData["All"] = file?.Screens ?? new List<MapScreen>();
        ViewData["Generated"] = file?.GeneratedUtc ?? "—";
        ViewData["Q"] = q ?? "";
        ViewData["Error"] = error;
        return View(screens);
    }
}
