using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// «أثر التجربة» (أمر المالك ٢٨ ديسمبر): حصر كل أثر لحافلة التجربة «فحص-1» ونوعها «فحص-001»
/// في كل جدول، بالعدد — للقراءة فقط. لا يُحذف شيء من هنا.
/// </summary>
[Authorize(Roles = "Owner,Trainer")]
public sealed class TraceController : Controller
{
    private const string BusNumber = "فحص-1";
    private readonly CodeBusDbContext _db;

    public TraceController(CodeBusDbContext db) => _db = db;

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var buses = await _db.Buses.AsNoTracking().Where(b => b.Number == BusNumber).ToListAsync(ct);
        var busIds = buses.Select(b => b.Id).ToList();
        var trips = busIds.Count == 0
            ? new List<Trip>()
            : await _db.Trips.AsNoTracking().Where(t => t.BusId != null && busIds.Contains(t.BusId.Value)).ToListAsync(ct);
        var tripIds = trips.Select(t => t.Id).ToList();
        var tickets = tripIds.Count == 0
            ? new List<Ticket>()
            : await _db.Tickets.AsNoTracking().Where(t => tripIds.Contains(t.TripId)).ToListAsync(ct);
        var ticketIds = tickets.Select(t => t.Id).ToList();
        var expenses = await _db.Expenses.AsNoTracking()
            .Where(e => (e.TripId != null && tripIds.Contains(e.TripId.Value))
                        || (e.Note != null && e.Note.Contains(BusNumber))
                        || (e.ReferenceNumber != null && e.ReferenceNumber.Contains(BusNumber)))
            .ToListAsync(ct);
        var expenseIds = expenses.Select(e => e.Id).ToList();
        var journal = await _db.JournalEntries.AsNoTracking()
            .Where(j => (j.SourceId != null && (ticketIds.Select(x => x.ToString()).Contains(j.SourceId)
                                              || expenseIds.Select(x => x.ToString()).Contains(j.SourceId))))
            .ToListAsync(ct);
        var journalIds = journal.Select(j => j.Id).ToList();

        var rows = new List<(string Table, int Count, string Note)>
        {
            ("الحافلات (Buses)", buses.Count, string.Join(" · ", buses.Select(b => $"{b.Number} / {b.BusType} / {b.SeatCapacity} مقعد"))),
            ("الرحلات (Trips)", trips.Count, string.Join(" · ", trips.Select(t => $"{t.Code} {t.LineName}"))),
            ("التذاكر (Tickets)", tickets.Count, string.Join(" · ", tickets.Select(t => t.TicketNumber))),
            ("تخصيص المقاعد (SeatAllocations)", tripIds.Count == 0 ? 0 : await _db.SeatAllocations.CountAsync(x => tripIds.Contains(x.TripId), ct), ""),
            ("قوائم الانتظار (SeatWaitlists)", tripIds.Count == 0 ? 0 : await _db.SeatWaitlists.CountAsync(x => tripIds.Contains(x.TripId), ct), ""),
            ("مراجعات الرحلات (TripReviews)", tripIds.Count == 0 ? 0 : await _db.TripReviews.CountAsync(x => tripIds.Contains(x.TripId), ct), ""),
            ("إشعارات الرحلات (TripNotices)", tripIds.Count == 0 ? 0 : await _db.TripNotices.CountAsync(x => tripIds.Contains(x.TripId), ct), ""),
            ("مواقع التتبع (TripLocations)", tripIds.Count == 0 ? 0 : await _db.TripLocations.CountAsync(x => tripIds.Contains(x.TripId), ct), ""),
            ("مسودات الحجز (BookingDrafts)", tripIds.Count == 0 ? 0 : await _db.BookingDrafts.CountAsync(x => tripIds.Contains(x.TripId), ct), ""),
            ("تعبئات الوقود (FuelLogs)", busIds.Count == 0 ? 0 : await _db.FuelLogs.CountAsync(x => busIds.Contains(x.BusId), ct), ""),
            ("تعبئات بتروآب (PetroAppFills)", await _db.PetroAppFills.CountAsync(x => (x.InternalNumber != null && x.InternalNumber.Contains("فحص")) || (x.PlateNumber != null && x.PlateNumber.Contains("فحص")), ct), string.Join(" · ", (await _db.PetroAppFills.AsNoTracking().Where(x => (x.InternalNumber != null && x.InternalNumber.Contains("فحص")) || (x.PlateNumber != null && x.PlateNumber.Contains("فحص"))).ToListAsync(ct)).Select(x => $"{x.InvoiceNumber} {x.Litres:0.##}ل {x.Cost:0.00}"))),
            ("المصروفات (Expenses)", expenses.Count, string.Join(" · ", expenses.Select(e => $"{e.Category} {e.Amount:0.00} {e.Note}"))),
            ("حركات الخزينة (TreasuryTransactions)", tripIds.Count == 0 ? 0 : await _db.TreasuryTransactions.CountAsync(x => x.TripId != null && tripIds.Contains(x.TripId.Value), ct), ""),
            ("القيود المحاسبية (JournalEntries)", journal.Count, string.Join(" · ", journal.Select(j => $"{j.SourceType}:{j.SourceId} {j.Memo}"))),
            ("سطور القيود (JournalLines)", journalIds.Count == 0 ? 0 : await _db.JournalLines.CountAsync(x => journalIds.Contains(x.JournalEntryId), ct), ""),
            ("سجلات الصيانة (BusMaintenances)", busIds.Count == 0 ? 0 : await _db.BusMaintenances.CountAsync(x => busIds.Contains(x.BusId), ct), ""),
            ("تذاكر الصيانة (MaintenanceTickets)", busIds.Count == 0 ? 0 : await _db.MaintenanceTickets.CountAsync(x => busIds.Contains(x.BusId), ct), ""),
            ("قطع تذاكر الصيانة (MaintenanceTicketParts)", await _db.MaintenanceTicketParts.CountAsync(x => busIds.Count > 0 && _db.MaintenanceTickets.Any(m => m.Id == x.TicketId && busIds.Contains(m.BusId)), ct), ""),
            ("مستندات تكلفة الصيانة (MaintenanceCostDocs)", busIds.Count == 0 ? 0 : await _db.MaintenanceCostDocs.CountAsync(x => busIds.Contains(x.BusId), ct), ""),
            ("فحوص ما قبل الإقلاع (PreTripChecks)", busIds.Count == 0 ? 0 : await _db.PreTripChecks.CountAsync(x => busIds.Contains(x.BusId), ct), ""),
            ("الإطارات (Tires)", busIds.Count == 0 ? 0 : await _db.Tires.CountAsync(x => busIds.Contains(x.BusId), ct), ""),
            ("خطط الصيانة الوقائية (PreventivePlans)", busIds.Count == 0 ? 0 : await _db.PreventivePlans.CountAsync(x => busIds.Contains(x.BusId), ct), ""),
            ("مستندات الأسطول (FleetDocuments)", busIds.Count == 0 ? 0 : await _db.FleetDocuments.CountAsync(x => busIds.Contains(x.OwnerId), ct), string.Join(" · ", (await _db.FleetDocuments.AsNoTracking().Where(x => busIds.Contains(x.OwnerId)).ToListAsync(ct)).Select(x => $"{x.OwnerType}:{x.Kind}"))),
            ("سجلات الرواتب/الحوافز للحافلة", 0, "لا علاقة للحافلة بها")
        };
        ViewData["Rows"] = rows;
        ViewData["BusFound"] = buses.Count;
        ViewData["Total"] = rows.Where(r => r.Table != "سجلات الرواتب/الحوافز للحافلة").Sum(r => r.Count);
        return View();
    }
}
