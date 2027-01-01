using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تقييم الراكب (قرار المالك ٢٥ ديسمبر): رمز لكل تذكرة يفتح صفحة تقييم عامة بلا تسجيل دخول.
/// تقييم واحد لكل رمز، والنتائج تُجمَّع لكل رحلة وسائق ومكتب بلا أي اسم راكب.
/// </summary>
public sealed class ReviewService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public ReviewService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public sealed record Rating(decimal Average, int Count);
    public sealed record GroupRow(string Name, decimal Average, int Count);
    public sealed record Worst(string TripLine, int Rating, string? Note, DateTime AtUtc);
    public sealed record Summary(decimal Average, int Count, IReadOnlyList<GroupRow> Trips,
        IReadOnlyList<GroupRow> Drivers, IReadOnlyList<GroupRow> Offices, IReadOnlyList<Worst> WorstNotes);

    /// <summary>رمز التقييم لهذه التذكرة — يُنشأ مرة واحدة ويُعاد نفسه بعدها.</summary>
    public async Task<TripReview> EnsureForTicketAsync(int ticketId, CancellationToken ct = default)
    {
        var existing = await _db.TripReviews.FirstOrDefaultAsync(r => r.TicketId == ticketId, ct);
        if (existing is not null) return existing;

        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) throw new InvalidOperationException("التذكرة غير موجودة.");
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        var office = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == ticket.OfficeId, ct);
        var driver = trip?.DriverId is int did
            ? await _db.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.Id == did, ct)
            : null;

        var row = new TripReview
        {
            Token = Guid.NewGuid().ToString("N")[..20],
            TicketId = ticket.Id,
            TicketNumber = ticket.TicketNumber,
            TripId = ticket.TripId,
            TripLine = trip?.LineName ?? "رحلة",
            DriverId = trip?.DriverId,
            DriverName = driver?.FullName,
            OfficeId = ticket.OfficeId,
            OfficeName = office?.Name ?? "مكتب",
            CreatedAtUtc = _clock.UtcNow
        };
        _db.TripReviews.Add(row);
        await _db.SaveChangesAsync(ct);
        return row;
    }

    public async Task<TripReview?> FindAsync(string token, CancellationToken ct = default)
        => await _db.TripReviews.FirstOrDefaultAsync(r => r.Token == token, ct);

    public static bool ValidRating(int value) => value is >= 1 and <= 5;

    public async Task<OperationResult<TripReview>> SubmitAsync(string token, int tripRating, int driverRating,
        int officeRating, string? note, CancellationToken ct = default)
    {
        var row = await FindAsync(token, ct);
        if (row is null) return OperationResult<TripReview>.Fail("رابط التقييم غير صحيح.", "not_found");
        if (row.SubmittedAtUtc is not null) return OperationResult<TripReview>.Fail("تم تسجيل تقييمك لهذه التذكرة بالفعل — شكرًا لك.", "already_submitted");
        if (!ValidRating(tripRating) || !ValidRating(driverRating) || !ValidRating(officeRating))
            return OperationResult<TripReview>.Fail("اختر تقييمًا من ١ إلى ٥ لكل بند.", "invalid_rating");

        row.TripRating = tripRating;
        row.DriverRating = driverRating;
        row.OfficeRating = officeRating;
        row.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        row.SubmittedAtUtc = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        return OperationResult<TripReview>.Ok(row);
    }

    /// <summary>تجميع للمالك: متوسطات لكل رحلة وسائق ومكتب + أسوأ الملاحظات — بلا أسماء ركاب.</summary>
    public async Task<Summary> SummaryAsync(CancellationToken ct = default)
    {
        var rows = await _db.TripReviews.AsNoTracking().Where(r => r.SubmittedAtUtc != null).ToListAsync(ct);
        if (rows.Count == 0) return new Summary(0m, 0, Array.Empty<GroupRow>(), Array.Empty<GroupRow>(), Array.Empty<GroupRow>(), Array.Empty<Worst>());

        decimal Avg(IEnumerable<TripReview> set, Func<TripReview, int> pick)
        {
            var list = set.Select(pick).Where(v => v > 0).ToList();
            return list.Count == 0 ? 0m : decimal.Round((decimal)list.Sum() / list.Count, 2);
        }
        GroupRow[] Group(IEnumerable<IGrouping<string, TripReview>> groups, Func<TripReview, int> pick)
            => groups.Select(g => new GroupRow(g.Key, Avg(g, pick), g.Count()))
                .Where(g => g.Average > 0)
                .OrderBy(g => g.Average).ThenByDescending(g => g.Count).ToArray();

        var overall = Avg(rows, r => r.TripRating);
        var trips = Group(rows.GroupBy(r => r.TripLine), r => r.TripRating);
        var drivers = Group(rows.Where(r => !string.IsNullOrWhiteSpace(r.DriverName)).GroupBy(r => r.DriverName!), r => r.DriverRating);
        var offices = Group(rows.GroupBy(r => r.OfficeName), r => r.OfficeRating);
        var worst = rows.Where(r => !string.IsNullOrWhiteSpace(r.Note))
            .OrderBy(r => r.TripRating).ThenBy(r => r.OfficeRating)
            .Take(15)
            .Select(r => new Worst(r.TripLine, r.TripRating, r.Note, r.SubmittedAtUtc ?? r.CreatedAtUtc))
            .ToList();
        return new Summary(overall, rows.Count, trips, drivers, offices, worst);
    }

    // ————————————————————————————————————————————————————————————————
    // تعديل المالك ٢٥ ديسمبر (251459440 · 251471656 · 251472857):
    // صفحة عامة واحدة فيها خمسة بنود: مكان الصعود · تقييم الموظف · تقييم السائق · شكوى · مسح التذكرة.
    // لا اسم راكب كامل ولا رقم على الصفحة العامة، ولا تقييم/شكوى بعد ٧ أيام من الرحلة،
    // واسم ورقم من قيّم/اشتكى يظهران في تقرير الإدارة والمالك فقط.
    // ————————————————————————————————————————————————————————————————

    public const int WindowDays = 7;

    public sealed record PublicInfo(string Token, string TicketNumber, string ShortName, int Seat,
        string TripLine, DateTime DepartureUtc, string OfficeName, string? OfficePhone, string? OfficeAddress,
        string? MapLink, string? EmployeeName, string? DriverName, string? ReviewerName, string? ReviewerPhone,
        bool WindowOpen, bool EmployeeRated, bool DriverRated, bool ComplaintFiled, string? ComplaintText,
        bool NeedsIdentity);

    public sealed record AdminRow(string TicketNumber, string TripLine, string? EmployeeName, string? DriverName,
        string ReviewerName, string ReviewerPhone, int EmployeeRating, int DriverRating,
        string? EmployeeNote, string? DriverNote, string? ComplaintText, string? ComplaintPhoto, DateTime AtUtc);

    /// <summary>الاسم المختصر: أول كلمة من اسم الراكب فقط — لا اسم كامل على صفحة عامة.</summary>
    public static string ShortName(string? fullName)
    {
        var t = (fullName ?? string.Empty).Trim();
        if (t.Length == 0) return "راكب";
        var i = t.IndexOf(' ');
        return i > 0 ? t[..i] : t;
    }

    public static string? MapLinkFor(decimal? lat, decimal? lon, string? mapUrl)
    {
        if (!string.IsNullOrWhiteSpace(mapUrl)) return mapUrl!.Trim();
        if (lat is decimal la && lon is decimal lo)
            return "https://www.google.com/maps?q=" + la.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)
                   + "," + lo.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    public async Task<PublicInfo?> PublicInfoAsync(string token, CancellationToken ct = default)
    {
        var row = await FindAsync(token, ct);
        if (row is null) return null;
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == row.TicketId, ct);
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == row.TripId, ct);
        var office = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == row.OfficeId, ct);
        var employee = ticket?.IssuedByUserId is int uid
            ? await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct)
            : null;
        var departure = trip?.DepartureAtUtc ?? row.CreatedAtUtc;
        var windowOpen = _clock.UtcNow <= departure.AddDays(WindowDays);
        return new PublicInfo(
            row.Token,
            ticket?.TicketNumber ?? row.TicketNumber,
            ShortName(ticket?.PassengerName),
            ticket?.SeatNumber ?? 0,
            row.TripLine,
            departure,
            office?.Name ?? row.OfficeName,
            office?.Phone,
            office?.Address,
            MapLinkFor(office?.Latitude, office?.Longitude, office?.MapUrl),
            employee?.FullName ?? employee?.UserName,
            row.DriverName,
            row.ReviewerName,
            row.ReviewerPhone,
            windowOpen,
            row.EmployeeRatedAtUtc is not null,
            row.DriverRatedAtUtc is not null,
            row.ComplaintAtUtc is not null,
            row.ComplaintText,
            !(((ticket?.PassengerName ?? "").Trim().Length >= 3 && (ticket?.PassengerPhone ?? "").Trim().Length >= 6)));
    }

    private async Task<OperationResult<TripReview>> GuardAsync(TripReview row, CancellationToken ct)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == row.TripId, ct);
        var departure = trip?.DepartureAtUtc ?? row.CreatedAtUtc;
        if (_clock.UtcNow > departure.AddDays(WindowDays))
            return OperationResult<TripReview>.Fail($"انتهت مدة التقييم — تُقبل التقييمات والشكاوى خلال {WindowDays} أيام من الرحلة.", "window_closed");
        return OperationResult<TripReview>.Ok(row);
    }

    /// <summary>الاسم والرقم: من التذكرة إن كانا مسجّلين، وإلا يُطلبان من الزائر (إلزاميان).</summary>
    private async Task<OperationResult<(string Name, string Phone)>> IdentityAsync(TripReview row, string? name, string? phone, CancellationToken ct)
    {
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == row.TicketId, ct);
        var n = (ticket?.PassengerName ?? string.Empty).Trim();
        var ph = (ticket?.PassengerPhone ?? string.Empty).Trim();
        if (n.Length >= 3 && ph.Length >= 6) return OperationResult<(string, string)>.Ok((n, ph));

        var fn = (name ?? string.Empty).Trim();
        var fp = new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (fn.Length < 3) return OperationResult<(string, string)>.Fail("اكتب اسمك قبل الإرسال.", "name_required");
        if (fp.Length < 8) return OperationResult<(string, string)>.Fail("اكتب رقم هاتفك قبل الإرسال.", "phone_required");
        return OperationResult<(string, string)>.Ok((fn, fp));
    }

    public async Task<OperationResult<TripReview>> SubmitEmployeeAsync(string token, int rating, string? note,
        string? reviewerName, string? reviewerPhone, CancellationToken ct = default)
    {
        var row = await FindAsync(token, ct);
        if (row is null) return OperationResult<TripReview>.Fail("رابط التقييم غير صحيح.", "not_found");
        if (!ValidRating(rating)) return OperationResult<TripReview>.Fail("اختر تقييمًا من ١ إلى ٥.", "invalid_rating");
        if (row.EmployeeRatedAtUtc is not null) return OperationResult<TripReview>.Fail("تم تقييم موظف الحجز بالفعل — شكرًا لك.", "already_submitted");
        var guard = await GuardAsync(row, ct);
        if (!guard.Succeeded) return guard;
        var id = await IdentityAsync(row, reviewerName, reviewerPhone, ct);
        if (!id.Succeeded) return OperationResult<TripReview>.Fail(id.Error, id.Code);

        row.EmployeeRating = rating;
        row.EmployeeNote = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        row.EmployeeRatedAtUtc = _clock.UtcNow;
        row.ReviewerName = id.Value.Name;
        row.ReviewerPhone = id.Value.Phone;
        await _db.SaveChangesAsync(ct);
        return OperationResult<TripReview>.Ok(row);
    }

    public async Task<OperationResult<TripReview>> SubmitDriverAsync(string token, int rating, string? note,
        string? reviewerName, string? reviewerPhone, CancellationToken ct = default)
    {
        var row = await FindAsync(token, ct);
        if (row is null) return OperationResult<TripReview>.Fail("رابط التقييم غير صحيح.", "not_found");
        if (!ValidRating(rating)) return OperationResult<TripReview>.Fail("اختر تقييمًا من ١ إلى ٥.", "invalid_rating");
        if (row.DriverRatedAtUtc is not null) return OperationResult<TripReview>.Fail("تم تقييم السائق بالفعل — شكرًا لك.", "already_submitted");
        var guard = await GuardAsync(row, ct);
        if (!guard.Succeeded) return guard;
        var id = await IdentityAsync(row, reviewerName, reviewerPhone, ct);
        if (!id.Succeeded) return OperationResult<TripReview>.Fail(id.Error, id.Code);

        row.DriverRating = rating;
        row.DriverNote = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        row.DriverRatedAtUtc = _clock.UtcNow;
        row.ReviewerName = id.Value.Name;
        row.ReviewerPhone = id.Value.Phone;
        await _db.SaveChangesAsync(ct);
        return OperationResult<TripReview>.Ok(row);
    }

    public async Task<OperationResult<TripReview>> SubmitComplaintAsync(string token, string? text, string? photoFile,
        string? reviewerName, string? reviewerPhone, CancellationToken ct = default)
    {
        var row = await FindAsync(token, ct);
        if (row is null) return OperationResult<TripReview>.Fail("رابط الشكوى غير صحيح.", "not_found");
        var body = (text ?? string.Empty).Trim();
        if (body.Length < 5) return OperationResult<TripReview>.Fail("اكتب بيان الشكوى قبل الإرسال.", "text_required");
        if (row.ComplaintAtUtc is not null) return OperationResult<TripReview>.Fail("تم إرسال شكوى لهذه التذكرة بالفعل.", "already_submitted");
        var guard = await GuardAsync(row, ct);
        if (!guard.Succeeded) return guard;
        var id = await IdentityAsync(row, reviewerName, reviewerPhone, ct);
        if (!id.Succeeded) return OperationResult<TripReview>.Fail(id.Error, id.Code);

        row.ComplaintText = body.Length > 2000 ? body[..2000] : body;
        row.ComplaintPhoto = photoFile;
        row.ComplaintAtUtc = _clock.UtcNow;
        row.ReviewerName = id.Value.Name;
        row.ReviewerPhone = id.Value.Phone;
        await _db.SaveChangesAsync(ct);
        return OperationResult<TripReview>.Ok(row);
    }

    /// <summary>سجل موحّد للمالك والإدارة: كل تقييم وشكوى باسم ورقم من قدّمه (لا يُعرض لغيرهما).</summary>
    private async Task<string?> EmployeeNameAsync(int ticketId, CancellationToken ct)
    {
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket?.IssuedByUserId is not int uid) return null;
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct);
        return user?.FullName ?? user?.UserName;
    }

    public async Task<IReadOnlyList<AdminRow>> AdminRowsAsync(CancellationToken ct = default)
    {
        var rows = await _db.TripReviews.AsNoTracking()
            .Where(r => r.EmployeeRatedAtUtc != null || r.DriverRatedAtUtc != null || r.ComplaintAtUtc != null || r.SubmittedAtUtc != null)
            .OrderByDescending(r => r.ComplaintAtUtc ?? r.DriverRatedAtUtc ?? r.EmployeeRatedAtUtc ?? r.SubmittedAtUtc)
            .Take(500)
            .ToListAsync(ct);
        var list = new List<AdminRow>();
        foreach (var r in rows)
        {
            var employee = r.EmployeeRating > 0 ? await EmployeeNameAsync(r.TicketId, ct) : null;
            list.Add(new AdminRow(r.TicketNumber, r.TripLine, employee, r.DriverName,
                r.ReviewerName ?? "—", r.ReviewerPhone ?? "—",
                r.EmployeeRating, r.DriverRating, r.EmployeeNote, r.DriverNote,
                r.ComplaintText, r.ComplaintPhoto,
                r.ComplaintAtUtc ?? r.DriverRatedAtUtc ?? r.EmployeeRatedAtUtc ?? r.SubmittedAtUtc ?? r.CreatedAtUtc));
        }
        return list;
    }
}
