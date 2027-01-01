using CodeBus.Core.Domain;
using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٣٩ (شريحة الكاشير بالباركود): يقرأ الكود الممسوح ويقول ما هو وإلى أي شاشة يذهب.
/// التذكرة المطبوعة تحمل QR بكود التذكرة نفسه، والرحلة لها كود، والفاتورة لها رقم — والمسح يفتح صاحب الكود مباشرة.
/// لا يُنشئ ولا يعدّل شيئًا: قراءة فقط.
/// </summary>
public sealed class BarcodeService
{
    private readonly CodeBusDbContext _db;

    public BarcodeService(CodeBusDbContext db) => _db = db;

    /// <summary>نتيجة المسح: النوع والمعرّف والاسم المعروض وشاشة الوصول.</summary>
    public sealed record Hit(string Kind, int Id, string Title, string Url);

    public static string Clean(string? raw) => (raw ?? string.Empty).Trim().Trim('"', '\'', ' ');

    public async Task<Hit?> LookupAsync(Actor actor, string? raw, CancellationToken ct = default)
    {
        var code = Clean(raw);
        if (code.Length < 2) return null;

        // ١) تذكرة بكودها (هذا ما يحمله QR في التذكرة المطبوعة).
        var ticket = await _db.Tickets.AsNoTracking()
            .Where(t => t.TicketNumber == code)
            .Select(t => new
            {
                t.Id, t.TicketNumber, t.PassengerName, t.SeatNumber, t.OfficeId,
                TripSupervisorId = t.Trip != null ? t.Trip.SupervisorId : (int?)null
            })
            .FirstOrDefaultAsync(ct);
        if (ticket is not null)
        {
            // عطل ٢٦ ديسمبر: المشرف لم يجد تذكرة رحلة مسندة إليه لأن البحث كان مقصورًا على مكتب التذكرة.
            // القاعدة: المالك/الصلاحية الشاملة، أو مكتب التذكرة، أو الرحلة مسندة إلى سجل مشرف هذا الحساب.
            var ownSupervisorTrip = ticket.TripSupervisorId is int tsid
                && await _db.Supervisors.AsNoTracking().AnyAsync(x => x.UserId == actor.UserId && x.Id == tsid, ct);
            if (actor.SeesAllOffices || actor.OfficeId == ticket.OfficeId || ownSupervisorTrip)
                return new Hit("ticket", ticket.Id,
                    $"تذكرة {ticket.TicketNumber} — {ticket.PassengerName} · كرسي {ticket.SeatNumber}",
                    "/Tickets/View/" + ticket.Id);
        }

        // ٢) رحلة بكودها.
        var trip = await _db.Trips.AsNoTracking()
            .Where(t => t.Code == code)
            .Select(t => new { t.Id, t.Code, t.LineName, t.OfficeId })
            .FirstOrDefaultAsync(ct);
        if (trip is not null && (actor.SeesAllOffices || actor.OfficeId == trip.OfficeId))
            return new Hit("trip", trip.Id, $"رحلة {trip.Code} — {trip.LineName}", "/Trips/Details/" + trip.Id);

        // ٣) فاتورة ضريبية برقمها.
        var invoice = await _db.SalesInvoices.AsNoTracking()
            .Where(i => i.Number == code)
            .Select(i => new { i.Id, i.Number, i.CustomerName, i.OfficeId })
            .FirstOrDefaultAsync(ct);
        if (invoice is not null && (actor.SeesAllOffices || actor.OfficeId == invoice.OfficeId))
            return new Hit("invoice", invoice.Id, $"فاتورة {invoice.Number} — {invoice.CustomerName}", "/Invoices/Pdf/" + invoice.Id);

        return null;
    }
}
