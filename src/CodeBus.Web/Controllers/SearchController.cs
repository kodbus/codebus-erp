using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>البحث الشامل (بند ٩): مربع واحد في كل الشاشات يبحث برقم التذكرة أو الاسم أو الموبايل.</summary>
[Authorize]
public class SearchController : Controller
{
    private readonly GlobalSearchService _search;

    public SearchController(GlobalSearchService search) => _search = search;

    [HttpGet]
    public async Task<IActionResult> Index(string? q, CancellationToken ct)
    {
        var results = await _search.SearchAsync(q, ct);
        return View(results);
    }
}
