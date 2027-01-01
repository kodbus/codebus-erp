using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تصدير كل البيانات (البند ٧٧): ملف CSV لكل جدول أساسي، بترميز UTF-8 مع BOM ليفتح بالعربي في Excel.
/// قراءة فقط — لا يعدّل شيئًا.
/// </summary>
public sealed class FullExportService
{
    public sealed record Sheet(string FileName, string Csv, int Rows);

    private readonly CodeBusDbContext _db;

    public FullExportService(CodeBusDbContext db) => _db = db;

    private static string Cell(object? v)
    {
        var s = v switch
        {
            null => "",
            DateTime d => d.ToString("yyyy-MM-dd HH:mm"),
            decimal m => m.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            bool b => b ? "نعم" : "لا",
            _ => v.ToString() ?? ""
        };
        if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
            s = "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    private static string Build(string header, IEnumerable<string[]> rows)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append('\uFEFF');
        sb.AppendLine(header);
        var n = 0;
        foreach (var r in rows) { sb.AppendLine(string.Join(",", r.Select(Cell))); n++; }
        return sb.ToString();
    }

    /// <summary>كل الأوراق: اسم الملف + محتواه + عدد سطوره.</summary>
    public async Task<IReadOnlyList<Sheet>> BuildAllAsync(CancellationToken ct = default)
    {
        var sheets = new List<Sheet>();

        var tickets = await _db.Tickets.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);
        sheets.Add(new Sheet("tickets.csv", Build("رقم التذكرة,الرحلة,الكرسي,الراكب,الهاتف,السعر,المدفوع,المتبقي,الحالة,المكتب,تاريخ الإصدار",
            tickets.Select(t => new[] { t.TicketNumber, t.TripId.ToString(), t.SeatNumber.ToString(), t.PassengerName,
                t.PassengerPhone, t.Price.ToString("0.##"), t.PaidAmount.ToString("0.##"),
                (t.Price - t.PaidAmount).ToString("0.##"), t.Status.ToString(), t.OfficeId.ToString(),
                Fmt.ToCairo(t.IssuedAtUtc).ToString("yyyy-MM-dd HH:mm") })), tickets.Count));

        var trips = await _db.Trips.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);
        var driverNames = await _db.Drivers.AsNoTracking().Select(d => new { d.Id, d.FullName }).ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
        sheets.Add(new Sheet("trips.csv", Build("كود الرحلة,الخط,من,إلى,الانطلاق,السعر,المقاعد,الحافلة,السائق,المكتب",
            trips.Select(t => new[] { t.Code, t.LineName, t.OriginCity, t.DestinationCity,
                Fmt.ToCairo(t.DepartureAtUtc).ToString("yyyy-MM-dd HH:mm"), t.TicketPrice.ToString("0.##"),
                t.SeatCapacity.ToString(), t.BusNumber, t.DriverId is int did && driverNames.TryGetValue(did, out var dn) ? dn : "", t.OfficeId.ToString() })), trips.Count));

        var treasury = await _db.TreasuryTransactions.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);
        sheets.Add(new Sheet("treasury.csv", Build("رقم الحركة,التاريخ,الاتجاه,المبلغ,الطريقة,التصنيف,البيان,المكتب,الخزنة,المرجع",
            treasury.Select(t => new[] { t.Id.ToString(), Fmt.ToCairo(t.OccurredAtUtc).ToString("yyyy-MM-dd HH:mm"),
                t.Direction == LedgerDirection.In ? "قبض" : "صرف", t.Amount.ToString("0.##"), t.Method, t.Category,
                t.Description, t.OfficeId.ToString(), t.CashBoxId?.ToString() ?? "", t.ReferenceNumber ?? "" })), treasury.Count));

        var entries = await _db.JournalEntries.AsNoTracking().OrderBy(e => e.Id).ToListAsync(ct);
        var lines = await _db.JournalLines.AsNoTracking().ToListAsync(ct);
        var byEntry = lines.GroupBy(l => l.JournalEntryId).ToDictionary(g => g.Key, g => g.ToList());
        var journalRows = new List<string[]>();
        foreach (var e in entries)
        {
            if (!byEntry.TryGetValue(e.Id, out var ls)) continue;
            foreach (var l in ls)
                journalRows.Add(new[] { e.EntryDate, e.Reference, e.Memo, e.SourceType, l.AccountCode ?? "",
                    l.Debit.ToString("0.##"), l.Credit.ToString("0.##"), e.CostCenter ?? "", e.OfficeId?.ToString() ?? "" });
        }
        sheets.Add(new Sheet("journal.csv", Build("التاريخ,المرجع,البيان,نوع المصدر,الحساب,مدين,دائن,مركز التكلفة,المكتب", journalRows), journalRows.Count));

        var expenses = await _db.Expenses.AsNoTracking().OrderBy(e => e.Id).ToListAsync(ct);
        sheets.Add(new Sheet("expenses.csv", Build("رقم المصروف,التاريخ,المبلغ,التصنيف,البيان,المكتب",
            expenses.Select(e => new[] { e.Id.ToString(), Fmt.ToCairo(e.OccurredAtUtc).ToString("yyyy-MM-dd"),
                e.Amount.ToString("0.##"), e.Category, e.Note ?? "", e.OfficeId.ToString() })), expenses.Count));

        var buses = await _db.Buses.AsNoTracking().OrderBy(b => b.Number).ToListAsync(ct);
        sheets.Add(new Sheet("buses.csv", Build("الحافلة,النوع,المقاعد,المكتب,نشطة",
            buses.Select(b => new[] { b.Number, b.BusType, b.SeatCapacity.ToString(), b.OfficeId.ToString(), b.IsActive ? "نعم" : "لا" })), buses.Count));

        var drivers = await _db.Drivers.AsNoTracking().OrderBy(d => d.FullName).ToListAsync(ct);
        sheets.Add(new Sheet("drivers.csv", Build("السائق,الهاتف,رخصة,انتهاء الرخصة,المكتب,نشط",
            drivers.Select(d => new[] { d.FullName, d.Phone, d.LicenseNumber ?? "", d.LicenceExpiry?.ToString("yyyy-MM-dd") ?? "",
                d.OfficeId.ToString(), d.IsActive ? "نعم" : "لا" })), drivers.Count));

        var customers = await _db.Customers.AsNoTracking().OrderBy(c => c.FullName).ToListAsync(ct);
        sheets.Add(new Sheet("customers.csv", Build("العميل,الهاتف,الموقف,ملاحظة,نشط",
            customers.Select(c => new[] { c.FullName, c.Phone, c.StationName ?? "", c.Note ?? "", c.IsActive ? "نعم" : "لا" })), customers.Count));

        var maint = await _db.MaintenanceTickets.AsNoTracking().OrderBy(m => m.Id).ToListAsync(ct);
        sheets.Add(new Sheet("maintenance.csv", Build("رقم التذكرة,الحافلة,نوع العطل,الفني,الحالة,قطع,عمل,مستندات,فتح,إغلاق",
            maint.Select(m => new[] { m.Number, m.BusId.ToString(), m.FaultType, m.TechnicianName ?? "",
                MaintenanceStatusNames.Of(m.Status), m.PartsCost.ToString("0.##"), m.LaborCost.ToString("0.##"),
                m.DocsCost.ToString("0.##"), Fmt.ToCairo(m.OpenedAtUtc).ToString("yyyy-MM-dd"),
                m.ClosedAtUtc is null ? "" : Fmt.ToCairo(m.ClosedAtUtc.Value).ToString("yyyy-MM-dd") })), maint.Count));

        return sheets;
    }
}
