using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>حجز جرى على جهاز الموظف بلا اتصال، في انتظار المزامنة (مواصفة المالك ٢٦ ديسمبر).</summary>
public sealed class OfflineTicket
{
    public string ClientId { get; set; } = "";
    public int TripId { get; set; }
    public int SeatNumber { get; set; }
    public string PassengerName { get; set; } = "";
    public string? PassengerPhone { get; set; }
    public decimal PaidAmount { get; set; }
    public string? PayMethod { get; set; }
    public string? EmployeeName { get; set; }
    public DateTime IssuedAtUtc { get; set; }
    public int Bags { get; set; }
    public decimal BagAmount { get; set; }
}

/// <summary>نتيجة مزامنة حجز واحد: أُصدر · معلّق للمراجعة · مرفوض.</summary>
public sealed record OfflineSyncResult(string ClientId, string Status, int? TicketId, string Message);

/// <summary>
/// مزامنة الحجوزات التي جرت بلا اتصال. القاعدة: المقعد الحر يُصدر بتوقيته الأصلي وباسم الموظف،
/// والمقعد الذي حُجز من جهاز آخر يُحفظ «معلّقًا للمراجعة» بلا إلغاء ولا كتابة فوق حجز أحد.
/// </summary>
public sealed class OfflineQueueService
{
    public const string Issued = "issued";
    public const string Pending = "pending";
    public const string Rejected = "rejected";

    private readonly CodeBusDbContext _db;
    private readonly BookingService _booking;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public OfflineQueueService(CodeBusDbContext db, BookingService booking, AuditService audit, IAppClock clock)
    {
        _db = db; _booking = booking; _audit = audit; _clock = clock;
    }

    public async Task<IReadOnlyList<OfflineSyncResult>> SyncAsync(Actor actor, IReadOnlyList<OfflineTicket> items,
        CancellationToken ct = default)
    {
        var results = new List<OfflineSyncResult>(items.Count);
        foreach (var item in items)
        {
            var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == item.TripId, ct);
            if (trip is null)
            {
                results.Add(new OfflineSyncResult(item.ClientId, Rejected, null, "الرحلة غير موجودة على السيرفر."));
                continue;
            }
            if (!actor.CanAccessOffice(trip.OfficeId))
            {
                results.Add(new OfflineSyncResult(item.ClientId, Rejected, null,
                    "مقاعد هذه الرحلة خارج نطاق مكتبك — لا يُسمح بالحجز عليها بلا اتصال."));
                continue;
            }
            if (trip.Status == TripStatus.Cancelled)
            {
                results.Add(new OfflineSyncResult(item.ClientId, Rejected, null, "الرحلة ملغاة، لا تُباع تذاكر عليها."));
                continue;
            }

            var seatBusy = await _db.SeatAllocations.AsNoTracking()
                .AnyAsync(a => a.TripId == item.TripId && a.SeatNumber == item.SeatNumber, ct);
            if (!seatBusy)
            {
                var issued = await _booking.BookSeatAsync(new BookSeatRequest
                {
                    TripId = item.TripId,
                    SeatNumber = item.SeatNumber,
                    Count = 1,
                    PassengerName = item.PassengerName,
                    PassengerPhone = item.PassengerPhone,
                    PaidCash = item.PaidAmount,
                    PayMethod = item.PayMethod,
                    Bags = item.Bags,
                    BagAmount = item.BagAmount,
                    IssuedAtUtc = item.IssuedAtUtc
                }, actor, ct);

                if (issued.Succeeded && issued.Value is { } ticket)
                {
                    _audit.Log(actor, "مزامنة حجز بلا اتصال", "Ticket", ticket.Id.ToString(),
                        $"تذكرة {ticket.TicketNumber} — أُصدرت بوقت الحجز الأصلي {item.IssuedAtUtc:yyyy-MM-dd HH:mm} بلا اتصال" +
                        (string.IsNullOrWhiteSpace(item.EmployeeName) ? "" : $" بواسطة {item.EmployeeName}") + $" (مرجع الجهاز {item.ClientId}).");
                    results.Add(new OfflineSyncResult(item.ClientId, Issued, ticket.Id, "أُصدرت التذكرة."));
                    continue;
                }
            }

            // المقعد لم يعد حرًّا (أو سبقنا جهاز آخر بين الفحص والحجز): يُحفظ معلّقًا للمراجعة.
            var pending = new Ticket
            {
                TicketNumber = $"T-{Fmt.ToCairo(item.IssuedAtUtc):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                TripId = item.TripId,
                SeatNumber = item.SeatNumber,
                PassengerName = item.PassengerName,
                PassengerPhone = string.IsNullOrWhiteSpace(item.PassengerPhone) ? null : item.PassengerPhone!.Trim(),
                Price = trip.TicketPrice,
                PaidAmount = item.PaidAmount,
                Status = TicketStatus.PendingReview,
                IssuedAtUtc = item.IssuedAtUtc,
                IssuedByUserId = actor.UserId,
                OfficeId = trip.OfficeId,
                BagCount = item.Bags is > 0 and <= 20 ? item.Bags : 0,
                BagAmount = item.BagAmount,
                PayMethod = string.IsNullOrWhiteSpace(item.PayMethod) ? "cash" : item.PayMethod!.Trim().ToLowerInvariant(),
                Note = $"حجز بلا اتصال معلّق للمراجعة — مرجع الجهاز {item.ClientId}"
            };
            _db.Tickets.Add(pending);
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "حجز بلا اتصال معلّق للمراجعة", "Ticket", pending.Id.ToString(),
                $"المقعد {item.SeatNumber} على رحلة {trip.Code} كان محجوزًا من جهاز آخر عند المزامنة. " +
                $"حُفظ حجز {item.PassengerName} معلّقًا للمراجعة بوقت {item.IssuedAtUtc:yyyy-MM-dd HH:mm}" +
                (string.IsNullOrWhiteSpace(item.EmployeeName) ? "" : $" بواسطة {item.EmployeeName}") + " — لم يُلغَ ولم يُكتب فوق حجز أحد.");
            await _db.SaveChangesAsync(ct);
            results.Add(new OfflineSyncResult(item.ClientId, Pending, pending.Id,
                "المقعد حُجز من جهاز آخر — حجزك محفوظ معلّقًا للمراجعة."));
        }
        return results;
    }
}
