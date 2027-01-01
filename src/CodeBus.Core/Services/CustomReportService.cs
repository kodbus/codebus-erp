using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تقرير مخصص (أمر المالك ٢٥ ديسمبر): يختار المالك المصدر والأعمدة والفترة، فيُبنى التقرير عند الطلب
/// ويُصدَّر CSV أو Excel. لا يُحفظ شيء ولا يُخزَّن تعريف تقرير — توليد مباشر من البيانات.
/// </summary>
public sealed class CustomReportService
{
    public sealed record Column(string Key, string Title);
    public sealed record Source(string Key, string Title, IReadOnlyList<Column> Columns);
    public sealed record Result(string SourceTitle, IReadOnlyList<Column> Columns, IReadOnlyList<string[]> Rows);

    public static readonly Source[] Sources =
    {
        new("tickets", "التذاكر", new Column[]
        {
            new("number", "رقم التذكرة"), new("seat", "الكرسي"), new("passenger", "الراكب"), new("phone", "الهاتف"),
            new("price", "السعر"), new("paid", "المدفوع"), new("due", "المتبقي"), new("status", "الحالة"),
            new("issued", "وقت الإصدار"), new("trip", "الرحلة"), new("line", "خط السير"), new("office", "المكتب"),
            new("board", "محطة الصعود"), new("paymethod", "طريقة الدفع")
        }),
        new("trips", "الرحلات", new Column[]
        {
            new("code", "كود الرحلة"), new("line", "خط السير"), new("from", "من"), new("to", "إلى"),
            new("departure", "الانطلاق"), new("arrival", "الوصول"), new("bus", "الحافلة"), new("driver", "السائق"),
            new("seats", "الكراسي"), new("price", "سعر التذكرة"), new("status", "الحالة"), new("office", "المكتب"),
            new("bookable", "متاحة للحجز"), new("charter", "رحلة خاصة")
        }),
        new("treasury", "الخزينة", new Column[]
        {
            new("when", "الوقت"), new("direction", "النوع"), new("amount", "المبلغ"), new("method", "الطريقة"),
            new("category", "البند"), new("description", "البيان"), new("reference", "المرجع"),
            new("trip", "الرحلة"), new("ticket", "التذكرة"), new("office", "المكتب"), new("box", "الخزنة"), new("user", "المستخدم")
        })
    };

    private readonly CodeBusDbContext _db;

    public CustomReportService(CodeBusDbContext db) => _db = db;

    public static Source? Find(string? key) => Sources.FirstOrDefault(s => s.Key == (key ?? "").Trim().ToLowerInvariant());

    public async Task<Result> BuildAsync(string? sourceKey, DateTime fromUtc, DateTime toUtc,
        IReadOnlyCollection<string>? selected, int? officeId, CancellationToken ct = default)
    {
        var src = Find(sourceKey) ?? Sources[0];
        var chosen = src.Columns.Where(c => selected is null || selected.Count == 0 || selected.Contains(c.Key)).ToList();
        if (chosen.Count == 0) chosen = src.Columns.Take(3).ToList();

        var rows = new List<string[]>();
        switch (src.Key)
        {
            case "trips":
            {
                var q = _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc);
                if (officeId is int oid) q = q.Where(t => t.OfficeId == oid);
                var list = await q.OrderBy(t => t.DepartureAtUtc).Take(5000).ToListAsync(ct);
                var offices = await OfficeNamesAsync(ct);
                var driverNames = await _db.Drivers.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.FullName, ct);
                foreach (var t in list)
                    rows.Add(chosen.Select(c => c.Key switch
                    {
                        "code" => t.Code,
                        "line" => t.LineName,
                        "from" => t.OriginCity,
                        "to" => t.DestinationCity,
                        "departure" => Fmt.DateTime12(t.DepartureAtUtc),
                        "arrival" => Fmt.DateTime12(t.ArrivalAtUtc),
                        "bus" => t.BusNumber,
                        "driver" => t.DriverId is int did ? driverNames.GetValueOrDefault(did, "") : "",
                        "seats" => t.SeatCapacity.ToString(),
                        "price" => t.TicketPrice.ToString("0.00"),
                        "status" => t.Status.Ar(),
                        "office" => offices.GetValueOrDefault(t.OfficeId, ""),
                        "bookable" => t.Bookable ? "نعم" : "لا",
                        "charter" => t.IsCharter ? "نعم" : "لا",
                        _ => ""
                    }).ToArray());
                break;
            }
            case "treasury":
            {
                var q = _db.TreasuryTransactions.AsNoTracking()
                    .Where(t => t.OccurredAtUtc >= fromUtc && t.OccurredAtUtc < toUtc);
                if (officeId is int oid) q = q.Where(t => t.OfficeId == oid);
                var list = await q.OrderBy(t => t.OccurredAtUtc).Take(5000).ToListAsync(ct);
                var offices = await OfficeNamesAsync(ct);
                var boxes = await _db.CashBoxes.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name, ct);
                var users = await _db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
                foreach (var t in list)
                    rows.Add(chosen.Select(c => c.Key switch
                    {
                        "when" => Fmt.DateTime12(t.OccurredAtUtc),
                        "direction" => t.Direction.Ar(),
                        "amount" => t.Amount.ToString("0.00"),
                        "method" => t.Method ?? "",
                        "category" => t.Category ?? "",
                        "description" => t.Description ?? "",
                        "reference" => t.ReferenceNumber ?? "",
                        "trip" => t.TripId?.ToString() ?? "",
                        "ticket" => t.TicketId?.ToString() ?? "",
                        "office" => t.OfficeId is int o ? offices.GetValueOrDefault(o, "") : "",
                        "box" => t.CashBoxId is int b ? boxes.GetValueOrDefault(b, "") : "",
                        "user" => users.GetValueOrDefault(t.UserId, ""),
                        _ => ""
                    }).ToArray());
                break;
            }
            default:
            {
                var q = _db.Tickets.AsNoTracking()
                    .Where(t => t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc);
                if (officeId is int oid) q = q.Where(t => t.OfficeId == oid);
                var list = await q.OrderBy(t => t.IssuedAtUtc).Take(5000).ToListAsync(ct);
                var trips = await _db.Trips.AsNoTracking()
                    .Where(t => list.Select(x => x.TripId).Contains(t.Id))
                    .Select(t => new { t.Id, t.Code, t.LineName, t.OfficeId }).ToListAsync(ct);
                var stations = await _db.Stations.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
                var offices = await OfficeNamesAsync(ct);
                foreach (var t in list)
                {
                    var trip = trips.FirstOrDefault(x => x.Id == t.TripId);
                    rows.Add(chosen.Select(c => c.Key switch
                    {
                        "number" => t.TicketNumber,
                        "seat" => t.SeatNumber.ToString(),
                        "passenger" => t.PassengerName ?? "",
                        "phone" => t.PassengerPhone ?? "",
                        "price" => t.Price.ToString("0.00"),
                        "paid" => t.PaidAmount.ToString("0.00"),
                        "due" => (t.Price - t.PaidAmount).ToString("0.00"),
                        "status" => t.Status.Ar(),
                        "issued" => Fmt.DateTime12(t.IssuedAtUtc),
                        "trip" => trip?.Code ?? "",
                        "line" => trip?.LineName ?? "",
                        "office" => offices.GetValueOrDefault(t.OfficeId, ""),
                        "board" => t.BoardStationId is int b ? stations.GetValueOrDefault(b, "") : "",
                        "paymethod" => t.PayMethod ?? "",
                        _ => ""
                    }).ToArray());
                }
                break;
            }
        }
        return new Result(src.Title, chosen, rows);
    }

    private async Task<Dictionary<int, string>> OfficeNamesAsync(CancellationToken ct)
        => await _db.Offices.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name, ct);
}
