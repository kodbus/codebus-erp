using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// رسالة جماعية: نص واحد لكل ركاب الرحلة، ويُفتح لكل راكب رابط واتساب جاهز.
/// الشاشة لا ترسل شيئًا من نفسها ولا تفتح أي رسالة تلقائيًا.
/// </summary>
[Authorize]
[RequireCapability(Capability.ViewTickets)]
public class MessagesController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly TripService _trips;
    private readonly SettingsService _settings;

    public MessagesController(CodeBusDbContext db, TripService trips, SettingsService settings)
    {
        _db = db;
        _trips = trips;
        _settings = settings;
    }

    public async Task<IActionResult> Index(int? tripId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var trips = await _trips.SearchAsync(new TripQuery { Take = 60 }, actor, ct);
        var selected = trips.FirstOrDefault(t => t.Id == tripId) ?? trips.FirstOrDefault();

        IReadOnlyList<Ticket> passengers = Array.Empty<Ticket>();
        if (selected is not null)
        {
            var list = await _trips.PassengerListAsync(actor, selected.Id, ct);
            if (list.Succeeded) passengers = list.Value!;
        }

        var brand = await _settings.BrandAsync(ct);
        return View(new GroupMessageViewModel
        {
            Trips = trips,
            Selected = selected,
            Passengers = passengers,
            CompanyName = brand.Company,
            CompanyPhone = brand.Phone,
            Template = await _settings.GetAsync(SettingsService.MsgTemplateTicket, SettingsService.DefaultTicketTemplate, ct)
        });
    }
}
