using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// لوحة الأعمال (أمر المالك ٢٩ ديسمبر): صفحة واحدة تجمع كل ما طُلب، بحالته الحقيقية ودليله والكود الذي ينفّذه.
/// المصدر ملف واحد `wwwroot/registry/requests.json` يُبنى تلقائيًا (لا تُنسخ البنود يدويًا في الصفحة).
/// لا يُدّعى «منفّذ» بلا دليل: البند بلا دليل يظهر بوسم «بلا دليل».
/// </summary>
[Authorize(Roles = "Owner,Manager,Trainer")]
public class BoardController : Controller
{
    private readonly IWebHostEnvironment _env;

    public BoardController(IWebHostEnvironment env) => _env = env;

    public sealed record BoardItem(string Id, string Request, string Date, string Status, string Build,
        List<string> Screenshots, List<string> Code, string Note);

    public sealed record BoardFile(string GeneratedUtc, List<BoardItem> Items);

    public IActionResult Index(string? status = null, string? q = null)
    {
        var path = Path.Combine(_env.WebRootPath, "registry", "requests.json");
        BoardFile? file = null;
        string? error = null;
        try
        {
            if (System.IO.File.Exists(path))
                file = JsonSerializer.Deserialize<BoardFile>(System.IO.File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            else error = "ملف السجل غير موجود: wwwroot/registry/requests.json";
        }
        catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }

        var items = file?.Items ?? new List<BoardItem>();
        if (!string.IsNullOrWhiteSpace(status) && status != "all")
            items = items.Where(i => i.Status == status).ToList();
        if (!string.IsNullOrWhiteSpace(q))
            items = items.Where(i => (i.Request + " " + i.Id + " " + (i.Note ?? "")).Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        ViewData["All"] = file?.Items ?? new List<BoardItem>();
        ViewData["Status"] = status ?? "all";
        ViewData["Q"] = q ?? "";
        ViewData["Generated"] = file?.GeneratedUtc ?? "—";
        ViewData["Error"] = error;
        return View(items);
    }
}
