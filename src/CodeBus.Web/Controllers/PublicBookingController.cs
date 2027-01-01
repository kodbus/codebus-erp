using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// الحجز الإلكتروني الذاتي (قرار المالك ٣١ ديسمبر): صفحة عامة يفتحها العميل من هاتفه.
/// لا تحتاج حسابًا، ولا تصدر تذكرة — تصدر «حجزًا بانتظار التأكيد» يؤكّده إنسان.
/// </summary>
[AllowAnonymous]
public class BookController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly OnlineBookingService _online;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public BookController(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
        _online = new OnlineBookingService(db, new HoldService(db, new AuditService(db, clock), clock),
            new BookingService(db, clock, new AuditService(db, clock)), new AuditService(db, clock), clock);
    }

    private async Task PrepareAsync(CancellationToken ct)
    {
        // لا تخزين لصفحات الحجز العامة (أمر main ٣١ ديسمبر): الهاتف لا يعرض نسخة محفوظة بعد أي نشر.
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["Expires"] = "0";
        Response.Headers["Vary"] = "Cookie";
        ViewData["Company"] = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        // رقم المحفظة الذي يحوّل عليه العميل (أمر المالك ٣١ ديسمبر) — وإن لم يُضبط فرقم الشركة.
        var wallet = await _settings.GetAsync(SettingsService.CompanyWallet, "", ct);
        ViewData["CompanyWallet"] = string.IsNullOrWhiteSpace(wallet) ? ViewData["CompanyPhone"] : wallet;
        await _online.ExpireAsync(ct);
    }

    [HttpGet("/book")]
    public async Task<IActionResult> Index(int? tripId, CancellationToken ct)
    {
        await PrepareAsync(ct);
        var trips = await _online.OpenTripsAsync(ct);
        ViewData["TripId"] = tripId;
        ViewData["Seats"] = Array.Empty<int>();
        if (tripId is int id)
        {
            var trip = trips.FirstOrDefault(t => t.Id == id) ?? await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
            if (trip is not null)
            {
                ViewData["Trip"] = trip;
                var taken = await _db.SeatAllocations.AsNoTracking().Where(a => a.TripId == id).Select(a => a.SeatNumber).ToListAsync(ct);
                var holds = await _db.Database.SqlQueryRaw<int>(
                    "SELECT SeatNumber AS Value FROM TicketHolds WHERE TripId = {0} AND ExpiresAtUtc > {1} AND Released = 0", id, _clock.UtcNow).ToListAsync(ct);
                var busy = taken.Concat(holds).ToHashSet();
                ViewData["Seats"] = Enumerable.Range(1, trip.SeatCapacity).Where(n => !busy.Contains(n)).ToList();
                ViewData["Taken"] = busy;
                // محطات الصعود والنزول وأسعارها (أمر المالك ٣١ ديسمبر) — بنفس قوائم شاشة المكتب.
                var stationList = await _online.StationsForTripAsync(trip, ct);
                var (boardList, _) = await TripStationOptions.DirectionalAsync(_db, trip, ct);
                ViewData["Stations"] = stationList;
                ViewData["BoardCount"] = boardList.Count;

                // مكتب كل محطة وأرقام دفعه (أمر المالك ٣١ ديسمبر): المحطة ← مكتبها ← محفظته/انستاباي.
                var stationIds = stationList.Where(x => x.Id.HasValue).Select(x => x.Id!.Value).ToList();
                var stOffice = new Dictionary<int, int?>();
                if (stationIds.Count > 0)
                    stOffice = await _db.Stations.AsNoTracking().Where(s => stationIds.Contains(s.Id))
                        .Select(s => new { s.Id, s.OfficeId }).ToDictionaryAsync(x => x.Id, x => x.OfficeId, ct);
                var officeIds = stOffice.Values.Where(v => v.HasValue).Select(v => v!.Value).Distinct().ToList();
                var officeRows = new List<Office>();
                if (officeIds.Count > 0)
                    officeRows = await _db.Offices.AsNoTracking().Where(of2 => officeIds.Contains(of2.Id)).ToListAsync(ct);
                var pay = new Dictionary<int, (int OfficeId, string OfficeName, string Wallet, string Insta)>();
                foreach (var kv in stOffice)
                {
                    var oid2 = kv.Value ?? 0;
                    var of = officeRows.FirstOrDefault(x => x.Id == oid2);
                    pay[kv.Key] = (oid2, of?.Name ?? "", of?.WalletNumber ?? "", of?.InstaPayAddress ?? "");
                }
                ViewData["StationPay"] = pay;

                // موجات الصعود (قرار ٣١ ديسمبر): وقت صعود كل محطة يظهر للراكب عند اختيار محطته.
                var waves = new Dictionary<string, string>();
                if (!string.IsNullOrWhiteSpace(trip.BoardWavesJson))
                {
                    try { waves = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(trip.BoardWavesJson!) ?? waves; } catch { }
                }
                ViewData["Waves"] = waves;

                // مقاعد كل مكتب في هذه الرحلة (من توزيع المقاعد بين المكاتب) — للشاشة وللحجب.
                var seatOffice = new Dictionary<int, int>();
                if (!string.IsNullOrWhiteSpace(trip.SeatAllocJson))
                {
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(trip.SeatAllocJson!);
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (!int.TryParse(prop.Name, out var oid)) continue;
                            if (!prop.Value.TryGetProperty("f", out var fEl) || !prop.Value.TryGetProperty("t", out var tEl)) continue;
                            var from = Math.Max(1, fEl.GetInt32());
                            var to = Math.Min(trip.SeatCapacity, tEl.GetInt32());
                            for (var n2 = from; n2 <= to; n2++) seatOffice[n2] = oid;
                        }
                    }
                    catch { /* توزيع تالف: لا نطاقات، فلا حجب */ }
                }
                ViewData["SeatOfficeCount"] = seatOffice.Count;

                // نفس خريطة المكتب: نحتاج حالة كل مقعد (لا قائمة المتاح فقط).
                ViewData["SeatInfos"] = Enumerable.Range(1, trip.SeatCapacity)
                    .Select(n => new SeatInfo(n, busy.Contains(n), null, null, null, seatOffice.TryGetValue(n, out var so) ? so : null)).ToList();
            }
        }
        return View(trips);
    }

    [HttpPost("/book/create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int tripId, int seatNumber, string? name, string? phone,
        int? boardStationId, int? alightStationId, string? boardStationName, string? alightStationName,
        CancellationToken ct)
    {
        await PrepareAsync(ct);
        var r = await _online.CreateAsync(tripId, seatNumber, name, phone, boardStationId, alightStationId,
            boardStationName, alightStationName, ct);
        if (!r.Succeeded || r.Value is null)
        {
            TempData["Error"] = r.Error;
            return RedirectToAction(nameof(Index), new { tripId });
        }
        // أمر المالك ١ يناير: بعد إكمال الحجز يُنشأ رابط دفع تلقائيًا ويُعرض في صفحة التأكيد
        // مع البيان وزر واتساب إلى رقم الراكب نفسه. لا يخصم شيئًا ولا يصدر تذكرة.
        try
        {
            var tripOffice = await _db.Trips.AsNoTracking().Where(t => t.Id == tripId)
                .Select(t => (int?)t.OfficeId).FirstOrDefaultAsync(ct);
            var link = new PaymentLink
            {
                Token = PaymentLinkService.NewToken(), TicketId = 0, Amount = r.Value.Amount,
                OfficeId = tripOffice, CreatedAtUtc = _clock.UtcNow, ExpiresAtUtc = _clock.UtcNow.AddHours(48),
                CreatedByUserId = 0, CreatedByName = "حجز إلكتروني",
                CustomerName = string.IsNullOrWhiteSpace(r.Value.PassengerName) ? null : r.Value.PassengerName.Trim(),
                CustomerWallet = string.IsNullOrWhiteSpace(r.Value.Phone) ? null : r.Value.Phone.Trim()
            };
            _db.PaymentLinks.Add(link);
            await _db.SaveChangesAsync(ct);
            await _settings.SetAsync($"booking.paylink.{r.Value.Code}", link.Token, ct);
        }
        catch { /* رابط الدفع لا يُسقط الحجز */ }
        return RedirectToAction(nameof(Status), new { code = r.Value.Code });
    }

    [HttpGet("/book/{code}")]
    public async Task<IActionResult> Status(string code, CancellationToken ct)
    {
        await PrepareAsync(ct);
        var b = await _online.FindAsync(code, ct);
        if (b is null) return NotFound();
        var tripOfBooking = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == b.TripId, ct);
        ViewData["Trip"] = tripOfBooking;
        // محطتا الحجز: من الحجز نفسه، واسمهما محفوظ معه.
        ViewData["BoardStation"] = b.BoardStationName;
        ViewData["AlightStation"] = b.AlightStationName;
        // رابط الدفع المحفوظ لهذا الحجز (إن أُنشئ) — للعرض على صفحة التأكيد.
        var token = await _settings.GetAsync($"booking.paylink.{b.Code}", "", ct);
        ViewData["PayUrl"] = string.IsNullOrWhiteSpace(token) ? "" : $"{Request.Scheme}://{Request.Host}/pl/{token}";
        return View(b);
    }

    [HttpPost("/book/{code}/pay")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Pay(string code, string? paymentRef, string? payerLast4, CancellationToken ct)
    {
        await PrepareAsync(ct);
        var r = await _online.AttachPaymentAsync(code, paymentRef, payerLast4, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? "وصلنا رقم العملية. مقعدك محفوظ باسمك، وبانتظار تأكيد الشركة."
            : r.Error;
        return RedirectToAction(nameof(Status), new { code });
    }
}
