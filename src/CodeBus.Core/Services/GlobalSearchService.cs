using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البحث الشامل (بند ٩ في ورقة المالك): رقم تذكرة أو اسم راكب أو موبايل أو اسم عميل أو كود رحلة،
/// من مربع واحد. قراءة فقط، وبحدود صريحة لكل نوع حتى لا يثقل البحث الصفحة.
/// </summary>
public class GlobalSearchService
{
    public const int PerKind = 10;
    private readonly CodeBusDbContext _db;

    public GlobalSearchService(CodeBusDbContext db) => _db = db;

    public sealed record TicketHit(int Id, string Number, string Passenger, string? Phone, string TripLine, DateTime DepartureAtUtc, decimal Price, TicketStatus Status);
    public sealed record CustomerHit(int Id, string FullName, string? Phone);
    public sealed record TripHit(int Id, string Code, string Line, DateTime DepartureAtUtc, TripStatus Status);

    public sealed record Results(string Query, IReadOnlyList<TicketHit> Tickets, IReadOnlyList<CustomerHit> Customers, IReadOnlyList<TripHit> Trips)
    {
        public int Total => Tickets.Count + Customers.Count + Trips.Count;
    }

    /// <summary>تطبيع الأرقام العربية والهندية إلى لاتينية حتى يجد البحث رقمًا مكتوبًا بأي لوحة مفاتيح.</summary>
    public static string Normalize(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return string.Empty;
        var s = q.Trim();
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch >= '\u0660' && ch <= '\u0669') sb.Append((char)('0' + (ch - '\u0660')));
            else if (ch >= '\u06F0' && ch <= '\u06F9') sb.Append((char)('0' + (ch - '\u06F0')));
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    public async Task<Results> SearchAsync(string? rawQuery, CancellationToken ct = default)
    {
        var q = Normalize(rawQuery);
        if (q.Length < 2)
            return new Results(q, Array.Empty<TicketHit>(), Array.Empty<CustomerHit>(), Array.Empty<TripHit>());

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.TicketNumber.Contains(q)
                     || t.PassengerName.Contains(q)
                     || (t.PassengerPhone != null && t.PassengerPhone.Contains(q)))
            .OrderByDescending(t => t.Id)
            .Take(PerKind)
            .Select(t => new TicketHit(t.Id, t.TicketNumber, t.PassengerName, t.PassengerPhone,
                                       t.Trip != null ? t.Trip.LineName : "", t.IssuedAtUtc, t.Price, t.Status))
            .ToListAsync(ct);

        var customers = await _db.Customers.AsNoTracking()
            .Where(c => c.FullName.Contains(q) || (c.Phone != null && c.Phone.Contains(q)))
            .OrderBy(c => c.FullName)
            .Take(PerKind)
            .Select(c => new CustomerHit(c.Id, c.FullName, c.Phone))
            .ToListAsync(ct);

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.Code.Contains(q) || t.LineName.Contains(q)
                     || t.OriginCity.Contains(q) || t.DestinationCity.Contains(q))
            .OrderByDescending(t => t.DepartureAtUtc)
            .Take(PerKind)
            .Select(t => new TripHit(t.Id, t.Code, t.LineName, t.DepartureAtUtc, t.Status))
            .ToListAsync(ct);

        return new Results(q, tickets, customers, trips);
    }
}
