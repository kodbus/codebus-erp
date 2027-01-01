using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

public sealed class TreasuryDayReport
{
    public DateTime DayStartUtc { get; init; }
    public Office? Office { get; init; }
    public decimal TotalIn { get; init; }
    public decimal TotalOut { get; init; }
    public decimal Balance => TotalIn - TotalOut;
    public IReadOnlyList<TreasuryTransaction> Items { get; init; } = Array.Empty<TreasuryTransaction>();
}

public sealed class TripStatementReport
{
    public Trip Trip { get; init; } = new();
    public IReadOnlyList<Ticket> Tickets { get; init; } = Array.Empty<Ticket>();
    public int IssuedCount { get; init; }
    public int CancelledCount { get; init; }
    public decimal Revenue { get; init; }
}

public sealed class OfficeSalesReport
{
    public Office? Office { get; init; }
    public DateTime FromUtc { get; init; }
    public DateTime ToUtc { get; init; }
    public int IssuedCount { get; init; }
    public int CancelledCount { get; init; }
    public decimal Revenue { get; init; }
    public IReadOnlyList<(DateTime Day, int Count, decimal Amount)> ByDay { get; init; } = Array.Empty<(DateTime, int, decimal)>();
}

/// <summary>التقارير: كشف خزينة يومي، كشف رحلة بكل تذاكرها، وكشف مبيعات مكتب.</summary>
public class ReportService
{
    private readonly CodeBusDbContext _db;

    public ReportService(CodeBusDbContext db) => _db = db;

    /// <summary>
    /// البند ٨٢ — إيراد الشحن في التقارير: شحنات يوم واحد (غير المبطلَة) وعددها وإجمالي أجورها
    /// والمحصَّل منها وغير المدفوع. يُقرأ من الشحنات نفسها لا من الخزينة، فيظهر الشحن غير المدفوع أيضًا.
    /// </summary>
    public async Task<ShipmentRevenueDay> ShipmentRevenueDayAsync(Actor actor, int? officeId, DateTime dayStartCairo, CancellationToken ct = default)
    {
        var start = dayStartCairo;
        var end = start.AddDays(1);
        var q = _db.Shipments.AsNoTracking().Where(s => s.AtUtc >= start && s.AtUtc < end && s.VoidedAtUtc == null);
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        if (scope is int sid) q = q.Where(s => s.OfficeId == sid);
        var rows = await q.Select(s => new { s.Amount, s.IsPaid }).ToListAsync(ct);
        if (rows.Count == 0) return new ShipmentRevenueDay(0, 0m, 0m, 0m, 0);
        var paid = decimal.Round(rows.Where(x => x.IsPaid).Sum(x => x.Amount), 2);
        var unpaid = decimal.Round(rows.Where(x => !x.IsPaid).Sum(x => x.Amount), 2);
        return new ShipmentRevenueDay(rows.Count, decimal.Round(rows.Sum(x => x.Amount), 2), paid, unpaid,
            rows.Count(x => x.IsPaid));
    }

    public async Task<TreasuryDayReport> DailyTreasuryAsync(Actor actor, int? officeId, DateTime cairoDay, CancellationToken ct = default)
    {
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var start = Fmt.FromCairo(cairoDay.Date);
        var end = start.AddDays(1);

        var query = _db.TreasuryTransactions.AsNoTracking().Where(t => t.OccurredAtUtc >= start && t.OccurredAtUtc < end);
        if (scope is not null) query = query.Where(t => t.OfficeId == scope);

        var items = await query.OrderBy(t => t.Id).ToListAsync(ct);
        var office = scope is null ? null : await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == scope, ct);

        return new TreasuryDayReport
        {
            DayStartUtc = start,
            Office = office,
            TotalIn = items.Where(t => t.Direction == LedgerDirection.In).Sum(t => t.Amount),
            TotalOut = items.Where(t => t.Direction == LedgerDirection.Out).Sum(t => t.Amount),
            Items = items
        };
    }

    public async Task<TripStatementReport?> TripStatementAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking()
            .Include(t => t.Office).Include(t => t.Bus).Include(t => t.Driver)
            .FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null || !actor.CanAccessOffice(trip.OfficeId)) return null;

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId)
            .OrderBy(t => t.SeatNumber)
            .ToListAsync(ct);

        return new TripStatementReport
        {
            Trip = trip,
            Tickets = tickets,
            IssuedCount = tickets.Count(t => t.Status == TicketStatus.Issued),
            CancelledCount = tickets.Count(t => t.Status == TicketStatus.Cancelled),
            Revenue = tickets.Where(t => t.Status == TicketStatus.Issued).Sum(t => t.Price)
        };
    }

    public async Task<OfficeSalesReport> OfficeSalesAsync(Actor actor, int? officeId, DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var start = Fmt.FromCairo(fromCairo.Date);
        var end = Fmt.FromCairo(toCairo.Date.AddDays(1));

        var query = _db.Tickets.AsNoTracking().Where(t => t.IssuedAtUtc >= start && t.IssuedAtUtc < end);
        if (scope is not null) query = query.Where(t => t.OfficeId == scope);

        var tickets = await query.ToListAsync(ct);
        var office = scope is null ? null : await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == scope, ct);

        var byDay = tickets
            .Where(t => t.Status == TicketStatus.Issued)
            .GroupBy(t => Fmt.ToCairo(t.IssuedAtUtc).Date)
            .OrderBy(g => g.Key)
            .Select(g => (g.Key, g.Count(), g.Sum(t => t.Price)))
            .ToList();

        return new OfficeSalesReport
        {
            Office = office,
            FromUtc = start,
            ToUtc = end,
            IssuedCount = tickets.Count(t => t.Status == TicketStatus.Issued),
            CancelledCount = tickets.Count(t => t.Status == TicketStatus.Cancelled),
            Revenue = tickets.Where(t => t.Status == TicketStatus.Issued).Sum(t => t.Price),
            ByDay = byDay
        };
    }
}

/// <summary>بناء ملفات CSV بترميز UTF-8 مع BOM ليفتح في Excel بعربية سليمة.</summary>
public static class Csv
{
    public static byte[] Build(IEnumerable<string> headers, IEnumerable<IEnumerable<string?>> rows)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(Escape)));
        foreach (var row in rows)
            sb.AppendLine(string.Join(",", row.Select(Escape)));

        var body = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
        var preamble = System.Text.Encoding.UTF8.GetPreamble();
        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    private static string Escape(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Contains('"') || text.Contains(',') || text.Contains('\n') || text.Contains('\r'))
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }
}

/// <summary>
/// بناء ملف Excel حقيقي (.xlsx) بلا أي مكتبة خارجية: حزمة OpenXML صغيرة (sheet + workbook + rels)
/// بخلايا نصية مضمّنة (inlineStr) وأرقام حقيقية، واتجاه الورقة من اليمين لليسار.
/// </summary>
public static class Excel
{
    public static byte[] Build(string sheetName, IEnumerable<string> headers, IEnumerable<IEnumerable<string?>> rows)
    {
        var headerList = headers.ToList();
        var rowList = rows.Select(r => r.ToList()).ToList();
        var sb = new System.Text.StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetPr><pageSetUpPr/></sheetPr><sheetViews><sheetView rightToLeft=\"1\" workbookViewId=\"0\"/></sheetViews><sheetData>");

        void AppendRow(int index, IReadOnlyList<string?> cells, bool bold)
        {
            sb.Append("<row r=\"").Append(index).Append("\">");
            for (var c = 0; c < cells.Count; c++)
            {
                var cellRef = ColumnName(c) + index;
                var raw = cells[c] ?? string.Empty;
                if (!bold && decimal.TryParse(raw, System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out var num))
                {
                    sb.Append("<c r=\"").Append(cellRef).Append("\"><v>")
                      .Append(num.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("</v></c>");
                }
                else
                {
                    sb.Append("<c r=\"").Append(cellRef).Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                      .Append(Xml(raw)).Append("</t></is></c>");
                }
            }
            sb.Append("</row>");
        }

        AppendRow(1, headerList, true);
        for (var i = 0; i < rowList.Count; i++) AppendRow(i + 2, rowList[i], false);
        sb.Append("</sheetData></worksheet>");
        var sheet = sb.ToString();

        var workbook = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets><sheet name=\"" + Xml(string.IsNullOrWhiteSpace(sheetName) ? "Report" : sheetName) +
            "\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";

        var workbookRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "</Relationships>";

        var rootRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>";

        var contentTypes = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "</Types>";

        using var ms = new System.IO.MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            void Put(string path, string content)
            {
                var entry = zip.CreateEntry(path, System.IO.Compression.CompressionLevel.Fastest);
                using var w = new System.IO.StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
                w.Write(content);
            }
            Put("[Content_Types].xml", contentTypes);
            Put("_rels/.rels", rootRels);
            Put("xl/workbook.xml", workbook);
            Put("xl/_rels/workbook.xml.rels", workbookRels);
            Put("xl/worksheets/sheet1.xml", sheet);
        }
        return ms.ToArray();
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        index++;
        while (index > 0)
        {
            var rem = (index - 1) % 26;
            name = (char)('A' + rem) + name;
            index = (index - 1) / 26;
        }
        return name;
    }

    private static string Xml(string value) => value
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\"", "&quot;").Replace("'", "&apos;");
}

/// <summary>إيراد الشحن في يوم واحد — البند ٨٢.</summary>
public sealed record ShipmentRevenueDay(int Count, decimal Total, decimal Paid, decimal Unpaid, int PaidCount)
{
    public decimal PaidPercent => Total <= 0 ? 0m : decimal.Round(Paid / Total * 100m, 0);
}
