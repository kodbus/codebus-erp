using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الحجز الإلكتروني الذاتي (قرار المالك ٣١ ديسمبر):
///  - العميل يختار رحلة ومقعدًا، فيُحجز المقعد ٣٠ دقيقة باسمه.
///  - يدفع على محفظة الشركة ويكتب رقم العملية ⇒ الحالة «مدفوع بانتظار التأكيد» **ولا يُحرَّر بالوقت**.
///  - **لا تصدر تذكرة إلا بضغطة إنسان** (مدير أو مشرف رحلة)، وتُسجَّل الضغطة في سجل التغيير.
///  - رقم العملية للتدقيق فقط، وليس دليل دفع.
/// </summary>
public sealed class OnlineBookingService
{
    private readonly CodeBusDbContext _db;
    private readonly HoldService _holds;
    private readonly BookingService _booking;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public OnlineBookingService(CodeBusDbContext db, HoldService holds, BookingService booking, AuditService audit, IAppClock clock)
    { _db = db; _holds = holds; _booking = booking; _audit = audit; _clock = clock; }

    public const int HoldMinutes = 30;

    /// <summary>أكواد قصيرة يقرأها العميل: ٦ أحرف بلا حروف متشابهة.</summary>
    private static string NewCode()
    {
        const string alphabet = "23456789ACDEFGHJKLMNPQRSTUVWXYZ";
        var rnd = System.Security.Cryptography.RandomNumberGenerator.GetBytes(6);
        var sb = new System.Text.StringBuilder(6);
        foreach (var b in rnd) sb.Append(alphabet[b % alphabet.Length]);
        return sb.ToString();
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                _db.Database.IsSqlServer()
                    ? "IF OBJECT_ID(N'[dbo].[OnlineBookings]', N'U') IS NULL CREATE TABLE [dbo].[OnlineBookings] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_OnlineBookings] PRIMARY KEY, [Code] nvarchar(20) NOT NULL DEFAULT N'', [TripId] int NOT NULL DEFAULT 0, [SeatNumber] int NOT NULL DEFAULT 0, [PassengerName] nvarchar(200) NOT NULL DEFAULT N'', [Phone] nvarchar(40) NOT NULL DEFAULT N'', [Amount] decimal(18,2) NOT NULL DEFAULT 0, [PaymentRef] nvarchar(120) NULL, [Status] nvarchar(30) NOT NULL DEFAULT N'awaiting_payment', [HoldId] int NULL, [CreatedAtUtc] datetime2 NOT NULL, [PaidAtUtc] datetime2 NULL, [ConfirmedAtUtc] datetime2 NULL, [ConfirmedByUserId] int NULL, [ConfirmedBy] nvarchar(200) NULL, [RejectReason] nvarchar(300) NULL, [TicketId] int NULL);"
                    : "CREATE TABLE IF NOT EXISTS OnlineBookings (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Code TEXT NOT NULL DEFAULT '', TripId INTEGER NOT NULL DEFAULT 0, SeatNumber INTEGER NOT NULL DEFAULT 0, PassengerName TEXT NOT NULL DEFAULT '', Phone TEXT NOT NULL DEFAULT '', Amount TEXT NOT NULL DEFAULT '0', PaymentRef TEXT NULL, Status TEXT NOT NULL DEFAULT 'awaiting_payment', HoldId INTEGER NULL, CreatedAtUtc TEXT NOT NULL, PaidAtUtc TEXT NULL, ConfirmedAtUtc TEXT NULL, ConfirmedByUserId INTEGER NULL, ConfirmedBy TEXT NULL, RejectReason TEXT NULL, TicketId INTEGER NULL);",
                ct);
        }
        catch { /* الجدول يُنشأ في التهيئة أيضًا */ }

        // محطتا الصعود والنزول (أمر المالك ٣١ ديسمبر): تُضاف لقاعدة قائمة بلا فقدان بيانات.
        foreach (var ddl in new[]
        {
            _db.Database.IsSqlServer()
                ? "IF COL_LENGTH('OnlineBookings','BoardStationId') IS NULL ALTER TABLE [OnlineBookings] ADD [BoardStationId] int NULL;"
                : "ALTER TABLE OnlineBookings ADD COLUMN BoardStationId INTEGER NULL;",
            _db.Database.IsSqlServer()
                ? "IF COL_LENGTH('OnlineBookings','AlightStationId') IS NULL ALTER TABLE [OnlineBookings] ADD [AlightStationId] int NULL;"
                : "ALTER TABLE OnlineBookings ADD COLUMN AlightStationId INTEGER NULL;",
            _db.Database.IsSqlServer()
                ? "IF COL_LENGTH('OnlineBookings','BoardStationName') IS NULL ALTER TABLE [OnlineBookings] ADD [BoardStationName] nvarchar(200) NULL;"
                : "ALTER TABLE OnlineBookings ADD COLUMN BoardStationName TEXT NULL;",
            _db.Database.IsSqlServer()
                ? "IF COL_LENGTH('OnlineBookings','AlightStationName') IS NULL ALTER TABLE [OnlineBookings] ADD [AlightStationName] nvarchar(200) NULL;"
                : "ALTER TABLE OnlineBookings ADD COLUMN AlightStationName TEXT NULL;",
            _db.Database.IsSqlServer()
                ? "IF COL_LENGTH('OnlineBookings','PayerLast4') IS NULL ALTER TABLE [OnlineBookings] ADD [PayerLast4] nvarchar(4) NULL;"
                : "ALTER TABLE OnlineBookings ADD COLUMN PayerLast4 TEXT NULL;"
        })
        {
            try { await _db.Database.ExecuteSqlRawAsync(ddl, ct); } catch { /* العمود موجود */ }
        }
    }

    /// <summary>محطة على خط الرحلة: معرّفها إن كانت محطة مسجَّلة، واسمها وترتيبها وسعر التذكرة منها.</summary>
    public sealed record TripStation(int? Id, string Name, int Order, decimal Fare);

    /// <summary>
    /// محطات الرحلة بالترتيب وأسعارها (أمر المالك ٣١ ديسمبر: «أريده أن يحدد محطة الصعود والنزول»).
    /// المصدر بالترتيب: محطات الخط المسجَّلة (Route.StopsJson) وأسعارها (Route.FaresJson)،
    /// وإلا المحطات الوسيطة المحفوظة على الرحلة، وإلا المصدر والوجهة فقط.
    /// سعر المحطة من أسعار الخط، وإن لم يكن لها سعر فسعر الرحلة كاملًا.
    /// </summary>
    public async Task<IReadOnlyList<TripStation>> StationsForTripAsync(Trip trip, CancellationToken ct = default)
    {
        var full = decimal.Round(trip.TicketPrice, 2);

        // نفس مصدر شاشة المكتب بالحرف: قوائم الرحلة (BoardStationsJson/AlightStationsJson) بترتيب خط السير
        // وبفلترة الاتجاه نفسها — فلا تختلف الصفحة العامة عن المكتب في محطة واحدة.
        var (board, alight) = await TripStationOptions.DirectionalAsync(_db, trip, ct);

        // أسعار المحطات من الخط المسجَّل المطابق لمصدر الرحلة ووجهتها (إن وُجد).
        var fares = new Dictionary<int, decimal>();
        try
        {
            var routes = await _db.Routes.AsNoTracking().Where(r => r.IsActive).ToListAsync(ct);
            var names = await _db.Stations.AsNoTracking().ToDictionaryAsync(st => st.Id, st => st.Name, ct);
            static string N(string? v) => new string((v ?? "").Where(ch => !char.IsWhiteSpace(ch)).ToArray()).Replace('أ', 'ا').Replace('إ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');
            var route = routes.FirstOrDefault(r =>
                names.TryGetValue(r.FromStationId, out var from) && names.TryGetValue(r.ToStationId, out var to)
                && N(from) == N(trip.OriginCity) && N(to) == N(trip.DestinationCity));
            if (route is not null) fares = RouteService.ParseFares(route).ToDictionary(kv => kv.Key, kv => kv.Value);
        }
        catch { /* لا خطوط بعد */ }

        // الترتيب: قائمة الصعود أولًا (سعرها من أسعار الخط)، ثم محطات النزول التي ليست في الصعود.
        var list = new List<TripStation>();
        var order = 0;
        var seen = new HashSet<int>();
        foreach (var st in board)
        {
            seen.Add(st.Id);
            list.Add(new TripStation(st.Id, st.Name, order++, fares.TryGetValue(st.Id, out var f) ? f : full));
        }
        foreach (var st in alight)
        {
            if (seen.Contains(st.Id)) continue;
            list.Add(new TripStation(st.Id, st.Name, order++, fares.TryGetValue(st.Id, out var f2) ? f2 : full));
        }

        // احتياط أخير فقط: رحلة بلا أي محطة مسجَّلة.
        if (list.Count == 0)
        {
            list.Add(new TripStation(null, string.IsNullOrWhiteSpace(trip.OriginCity) ? trip.LineName : trip.OriginCity, 0, full));
            list.Add(new TripStation(null, string.IsNullOrWhiteSpace(trip.DestinationCity) ? trip.LineName : trip.DestinationCity, 1, full));
        }
        return list;
    }

    /// <summary>الرحلات المعروضة للعميل: مجدولة، لم تنطلق، وفيها مقاعد.</summary>
    public async Task<IReadOnlyList<Trip>> OpenTripsAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        return await _db.Trips.AsNoTracking()
            .Where(t => t.Status == TripStatus.Scheduled && t.DepartureAtUtc > now)
            .OrderBy(t => t.DepartureAtUtc).Take(40).ToListAsync(ct);
    }

    public async Task<OnlineBooking?> FindAsync(string code, CancellationToken ct = default)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        if (c.Length == 0) return null;
        return await _db.OnlineBookings.AsNoTracking().FirstOrDefaultAsync(b => b.Code == c, ct);
    }

    /// <summary>إنشاء حجز إلكتروني: يحجز المقعد ٣٠ دقيقة باسم العميل.</summary>
    public async Task<OperationResult<OnlineBooking>> CreateAsync(int tripId, int seatNumber, string? name, string? phone,
        int? boardStationId, int? alightStationId, string? boardStationName, string? alightStationName,
        CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var nm = (name ?? "").Trim();
        var ph = new string((phone ?? "").Where(ch => char.IsDigit(ch) || ch == '+').ToArray());
        if (nm.Length < 3) return OperationResult<OnlineBooking>.Fail("اكتب اسمك كما في البطاقة.", "name_required");
        if (ph.Length < 8) return OperationResult<OnlineBooking>.Fail("اكتب رقم هاتف صحيح.", "phone_required");

        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<OnlineBooking>.Fail("الرحلة غير موجودة.", "no_trip");
        if (trip.Status != TripStatus.Scheduled || trip.DepartureAtUtc <= _clock.UtcNow)
            return OperationResult<OnlineBooking>.Fail("هذه الرحلة لم تعد متاحة للحجز.", "trip_closed");
        if (seatNumber < 1 || seatNumber > trip.SeatCapacity)
            return OperationResult<OnlineBooking>.Fail("رقم المقعد غير صحيح.", "bad_seat");

        // المقعد: لا يُحجز إن كان مباعًا أو عليه حجز مؤقت سارٍ.
        var taken = await _db.SeatAllocations.AsNoTracking().AnyAsync(a => a.TripId == tripId && a.SeatNumber == seatNumber, ct);
        if (taken) return OperationResult<OnlineBooking>.Fail("هذا المقعد حُجز للتوّ. اختر مقعدًا آخر.", "seat_taken");
        if (await _holds.HasActiveAsync(tripId, seatNumber, ct))
            return OperationResult<OnlineBooking>.Fail("هذا المقعد محجوز مؤقتًا الآن. اختر مقعدًا آخر.", "seat_held");

        // المحطتان (أمر المالك ٣١ ديسمبر): لا تُقبل محطة من خط آخر، والنزول بعد الصعود،
        // والسعر سعر المحطة من أسعار الخط، وإن لم يكن لها سعر فسعر الرحلة كاملًا.
        var stops = await StationsForTripAsync(trip, ct);
        var board = boardStationId is int bId && bId > 0 ? stops.FirstOrDefault(x => x.Id == bId) : null;
        var alight = alightStationId is int aId && aId > 0 ? stops.FirstOrDefault(x => x.Id == aId) : null;
        // محطة بلا معرّف (من المحطات الوسيطة على الرحلة): تُطابق بالاسم.
        var bName = (boardStationName ?? "").Trim();
        var aName = (alightStationName ?? "").Trim();
        if (board is null && bName.Length > 0) board = stops.FirstOrDefault(x => x.Name == bName);
        if (alight is null && aName.Length > 0) alight = stops.FirstOrDefault(x => x.Name == aName);
        if (boardStationId is > 0 && board is null)
            return OperationResult<OnlineBooking>.Fail("محطة الصعود ليست من محطات هذه الرحلة.", "bad_board");
        if (alightStationId is > 0 && alight is null)
            return OperationResult<OnlineBooking>.Fail("محطة النزول ليست من محطات هذه الرحلة.", "bad_alight");
        if (board is not null && alight is not null && alight.Order <= board.Order)
            return OperationResult<OnlineBooking>.Fail("محطة النزول يجب أن تكون بعد محطة الصعود.", "bad_segment");
        var fare = board is not null ? board.Fare : decimal.Round(trip.TicketPrice, 2);
        if (fare <= 0) fare = decimal.Round(trip.TicketPrice, 2);

        // نطاق المكتب (أمر المالك ٣١ ديسمبر): المقعد يجب أن يكون داخل مقاعد مكتب محطة الصعود.
        // الحجب هنا في الخادم لا في الشاشة فقط.
        if (board?.Id is int boardStationId2)
        {
            var boardOfficeId = await _db.Stations.AsNoTracking().Where(s => s.Id == boardStationId2)
                .Select(s => (int?)s.OfficeId).FirstOrDefaultAsync(ct);
            if (boardOfficeId is int oid && !string.IsNullOrWhiteSpace(trip.SeatAllocJson))
            {
                var range = TripService.AllocOf(trip.SeatAllocJson, oid);
                if (range is null)
                    return OperationResult<OnlineBooking>.Fail("هذا المكتب ليس له مقاعد في هذه الرحلة.", "seat_not_in_range");
                if (seatNumber < range.Value.From || seatNumber > range.Value.To)
                    return OperationResult<OnlineBooking>.Fail(
                        $"مقاعد مكتب هذه المحطة من {range.Value.From} إلى {range.Value.To} — اختر مقعدًا داخل نطاق مكتبك.", "seat_not_in_range");
            }
        }

        // الحجز المؤقت ٣٠ دقيقة (نفس نظام الحجوزات المؤقتة المستخدم في المكتب).
        var guest = new Actor(0, "حجز إلكتروني", Role.BookingClerk, null, (int?)null);
        var hold = await _holds.CreateAsync(tripId, seatNumber, nm, ph, HoldMinutes, guest, ct);
        if (!hold.Succeeded) return OperationResult<OnlineBooking>.Fail(hold.Error ?? "تعذّر حجز المقعد مؤقتًا.", hold.Code ?? "hold_failed");
        var holdId = await _holds.LatestForSeatAsync(tripId, seatNumber, ct);


        var booking = new OnlineBooking
        {
            Code = NewCode(),
            TripId = tripId,
            SeatNumber = seatNumber,
            PassengerName = nm,
            Phone = ph,
            BoardStationId = board?.Id,
            AlightStationId = alight?.Id,
            BoardStationName = board?.Name,
            AlightStationName = alight?.Name,
            Amount = fare,
            Status = "awaiting_payment",
            HoldId = holdId?.Id,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.OnlineBookings.Add(booking);
        await _db.SaveChangesAsync(ct);
        return OperationResult<OnlineBooking>.Ok(booking);
    }

    /// <summary>
    /// إدخال رقم العملية بعد الدفع. **لا يُقبل على مقعد حُرر**، ويُحوَّل الحجز إلى «مدفوع بانتظار التأكيد»
    /// فلا يُحرَّر بالوقت بعد ذلك أبدًا.
    /// </summary>
    public async Task<OperationResult<OnlineBooking>> AttachPaymentAsync(string code, string? paymentRef, string? payerLast4, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var c = (code ?? "").Trim().ToUpperInvariant();
        var booking = await _db.OnlineBookings.FirstOrDefaultAsync(b => b.Code == c, ct);
        if (booking is null) return OperationResult<OnlineBooking>.Fail("الكود غير موجود.", "not_found");
        var reference = (paymentRef ?? "").Trim();
        if (reference.Length < 4) return OperationResult<OnlineBooking>.Fail("اكتب رقم العملية كما ظهر في المحفظة.", "ref_required");
        // آخر ٤ أرقام من رقم المُحوِّل (أمر المالك ٣١ ديسمبر): أربعة أرقام بالضبط، ومطلوبة.
        var last4 = new string((payerLast4 ?? "").Where(char.IsDigit).ToArray());
        if (last4.Length != 4) return OperationResult<OnlineBooking>.Fail("اكتب آخر ٤ أرقام من الرقم الذي حوّلت منه.", "last4_required");
        booking.PayerLast4 = last4;
        if (booking.Status == "confirmed") return OperationResult<OnlineBooking>.Fail("هذا الحجز مؤكَّد بالفعل وتذكرتك صادرة.", "already_confirmed");
        if (booking.Status is "rejected" or "expired")
            return OperationResult<OnlineBooking>.Fail("انتهت مدة حجز هذا المقعد ولم يعد متاحًا. اختر مقعدًا آخر — وسيُرد مبلغك إن كنت حوّلت.", "seat_gone");

        // المقعد المحرَّر لا يقبل دفعًا أبدًا.
        if (booking.Status == "awaiting_payment")
        {
            var stillHeld = booking.HoldId is int hid && await _holds.FindAsync(hid, ct) is { } h && h.ExpiresAtUtc > _clock.UtcNow;
            var sold = await _db.SeatAllocations.AsNoTracking().AnyAsync(a => a.TripId == booking.TripId && a.SeatNumber == booking.SeatNumber, ct);
            if (!stillHeld || sold)
            {
                booking.Status = "expired";
                await _db.SaveChangesAsync(ct);
                return OperationResult<OnlineBooking>.Fail("انتهت مدة الحجز (٣٠ دقيقة) وتحرَّر المقعد. اختر مقعدًا آخر — وسيُرد مبلغك إن كنت حوّلت.", "seat_gone");
            }
        }

        booking.PaymentRef = reference.Length > 120 ? reference[..120] : reference;
        booking.PaidAtUtc = _clock.UtcNow;
        booking.Status = "paid_pending";
        await _db.SaveChangesAsync(ct);
        return OperationResult<OnlineBooking>.Ok(booking);
    }

    /// <summary>الحجوزات التي تحتاج ضغطة إنسان: المدفوعة بانتظار التأكيد (والمنتظرة للدفع للعرض).</summary>
    public async Task<IReadOnlyList<OnlineBooking>> PendingAsync(CancellationToken ct = default) =>
        await _db.OnlineBookings.AsNoTracking()
            .Where(b => b.Status == "paid_pending" || b.Status == "awaiting_payment")
            .OrderByDescending(b => b.PaidAtUtc ?? b.CreatedAtUtc).Take(200).ToListAsync(ct);

    /// <summary>
    /// أمر المالك ٣١ ديسمبر: إشعار شاشة «الحجوزات الإلكترونية» بحجز جديد من صفحة الحجز العامة.
    /// قراءة خفيفة: عدّاد + آخر ٨ صفوف فقط فوق علامة مائية (Id)، بلا تحميل الجدول كله.
    /// </summary>
    public async Task<(int Count, IReadOnlyList<NewOnlineBookingRow> Items)> NewSinceAsync(int afterId, int take = 8, CancellationToken ct = default)
    {
        if (afterId < 0) afterId = 0;
        var q = _db.OnlineBookings.AsNoTracking().Where(b => b.Id > afterId);
        var count = await q.CountAsync(ct);
        if (count == 0) return (0, Array.Empty<NewOnlineBookingRow>());
        var items = await q.OrderByDescending(b => b.Id).Take(take)
            .Select(b => new NewOnlineBookingRow(b.Id, b.Code, b.PassengerName, b.SeatNumber, b.TripId, b.CreatedAtUtc, b.Status))
            .ToListAsync(ct);
        return (count, items);
    }

    /// <summary>
    /// أمر المالك ٣١ ديسمبر (تكملة الإشعارات): الحجوزات التي أرسل صاحبها خطوة الدفع بعد وقت معيّن.
    /// قراءة خفيفة على عمود PaidAtUtc فقط، بلا تحميل الجدول.
    /// </summary>
    public async Task<(int Count, IReadOnlyList<PaidOnlineBookingRow> Items)> PaidSinceAsync(DateTime afterUtc, int take = 8, CancellationToken ct = default)
    {
        var q = _db.OnlineBookings.AsNoTracking().Where(b => b.PaidAtUtc != null && b.PaidAtUtc > afterUtc);
        var count = await q.CountAsync(ct);
        if (count == 0) return (0, Array.Empty<PaidOnlineBookingRow>());
        var items = await q.OrderByDescending(b => b.PaidAtUtc).Take(take)
            .Select(b => new PaidOnlineBookingRow(b.Id, b.Code, b.PassengerName, b.Amount, b.PaymentRef, b.PayerLast4,
                b.TripId, b.SeatNumber, b.PaidAtUtc!.Value))
            .ToListAsync(ct);
        return (count, items);
    }

    /// <summary>أعلى معرّف حجز إلكتروني الآن — علامة البداية للإشعار عند فتح الشاشة.</summary>
    public async Task<int> MaxIdAsync(CancellationToken ct = default) =>
        await _db.OnlineBookings.AsNoTracking().OrderByDescending(b => b.Id).Select(b => b.Id).FirstOrDefaultAsync(ct);

    public async Task<OnlineBooking?> FindByIdAsync(int id, CancellationToken ct = default) =>
        await _db.OnlineBookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);

    /// <summary>
    /// التأكيد بضغطة واحدة: تُصدر التذكرة باسم العميل، ويُقيَّد المبلغ في الخزنة **في نفس المعاملة**،
    /// ويُسجَّل من أكّد ومتى. لا تُصدر تذكرة إن لم يكن الحجز مدفوعًا بانتظار التأكيد.
    /// </summary>
    public async Task<OperationResult<Ticket>> ConfirmAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<Ticket>.Fail("ليس لديك صلاحية تأكيد الحجوزات.", "forbidden");

        // لا نفتح معاملة خارجية: BookSeatAsync يفتح معاملته ويكتب التذكرة والخزنة فيها معًا.
        var booking = await _db.OnlineBookings.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (booking is null) return OperationResult<Ticket>.Fail("الحجز غير موجود.", "not_found");
        if (booking.Status == "confirmed") return OperationResult<Ticket>.Fail("هذا الحجز مؤكَّد بالفعل.", "already_confirmed");
        if (booking.Status != "paid_pending")
            return OperationResult<Ticket>.Fail("لا يُؤكَّد حجز لم يُسجَّل دفعُه بعد.", "not_paid");

        var request = new BookSeatRequest
        {
            TripId = booking.TripId,
            SeatNumber = booking.SeatNumber,
            PassengerName = booking.PassengerName,
            PassengerPhone = booking.Phone,
            PaidAmount = booking.Amount,
            PaidCash = booking.Amount,
            PayMethod = "insta",
            // المحطتان تنتقلان إلى التذكرة فتُطبعان عليها (أمر المالك ٣١ ديسمبر).
            BoardStationId = booking.BoardStationId,
            AlightStationId = booking.AlightStationId,
            Note = $"حجز إلكتروني {booking.Code} — رقم العملية {booking.PaymentRef}"
        };
        var result = await _booking.BookSeatAsync(request, actor, ct);
        if (!result.Succeeded || result.Value is null)
            return OperationResult<Ticket>.Fail(result.Error ?? "تعذّر إصدار التذكرة.", result.Code ?? "book_failed");

        var ticket = result.Value;
        booking.Status = "confirmed";
        booking.TicketId = ticket.Id;
        booking.ConfirmedAtUtc = _clock.UtcNow;
        booking.ConfirmedByUserId = actor.UserId;
        booking.ConfirmedBy = actor.UserName;
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "تأكيد حجز إلكتروني", "OnlineBooking", booking.Id.ToString(),
            $"{booking.Code} — {booking.PassengerName} — مقعد {booking.SeatNumber} — {Fmt.Money(booking.Amount)} — تذكرة {ticket.TicketNumber}");
        await _db.SaveChangesAsync(ct);

        if (booking.HoldId is int hid)
        {
            try { await _holds.ReleaseAsync(hid, actor, ct); } catch { /* التذكرة صدرت، والتحرير تحصيل حاصل */ }
        }
        return OperationResult<Ticket>.Ok(ticket);
    }

    /// <summary>الرفض بسبب مكتوب: يُسجَّل في سجل التغيير ويعود المقعد للبيع.</summary>
    public async Task<OperationResult> RejectAsync(Actor actor, int id, string? reason, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult.Fail("ليس لديك صلاحية رفض الحجوزات.", "forbidden");
        var why = (reason ?? "").Trim();
        if (why.Length < 3) return OperationResult.Fail("اكتب سبب الرفض (لم يصل المبلغ / المبلغ ناقص / رقم مختلف).", "reason_required");

        var booking = await _db.OnlineBookings.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (booking is null) return OperationResult.Fail("الحجز غير موجود.", "not_found");
        if (booking.Status == "confirmed") return OperationResult.Fail("الحجز مؤكَّد ولا يُرفض بعد إصدار التذكرة.", "already_confirmed");

        booking.Status = "rejected";
        booking.RejectReason = why.Length > 300 ? why[..300] : why;
        await _db.SaveChangesAsync(ct);
        if (booking.HoldId is int hid)
        {
            try { await _holds.ReleaseAsync(hid, actor, ct); } catch { }
        }
        _audit.Log(actor, "رفض حجز إلكتروني", "OnlineBooking", booking.Id.ToString(),
            $"{booking.Code} — {booking.PassengerName} — السبب: {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>تحرير الحجوزات غير المدفوعة التي انتهت مدتها (لا يمسّ المدفوع أبدًا).</summary>
    public async Task<int> ExpireAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var now = _clock.UtcNow;
        var stale = await _db.OnlineBookings
            .Where(b => b.Status == "awaiting_payment" && b.CreatedAtUtc < now.AddMinutes(-HoldMinutes))
            .ToListAsync(ct);
        foreach (var b in stale)
        {
            b.Status = "expired";
            if (b.HoldId is int hid)
            {
                try { await _holds.ReleaseAsync(hid, new Actor(0, "النظام", Role.Owner, null, (int?)null), ct); } catch { }
            }
        }
        if (stale.Count > 0) await _db.SaveChangesAsync(ct);
        return stale.Count;
    }

    /// <summary>حجوزات رحلة معيّنة لعرضها في كشف الرحلة (برتقالي بانتظار التأكيد، وأحمر إن طال الانتظار).</summary>
    public async Task<IReadOnlyList<OnlineBooking>> ForTripAsync(int tripId, CancellationToken ct = default) =>
        await _db.OnlineBookings.AsNoTracking()
            .Where(b => b.TripId == tripId && (b.Status == "awaiting_payment" || b.Status == "paid_pending"))
            .OrderBy(b => b.SeatNumber).ToListAsync(ct);

/// <summary>صف خفيف لحجز إلكتروني جديد (للإشعار فقط).</summary>
public sealed record NewOnlineBookingRow(int Id, string Code, string PassengerName, int SeatNumber, int TripId, DateTime CreatedAtUtc, string Status);

/// <summary>صف خفيف لحجز أرسل صاحبه خطوة الدفع (للإشعار فقط).</summary>
public sealed record PaidOnlineBookingRow(int Id, string Code, string PassengerName, decimal Amount, string? PaymentRef,
    string? PayerLast4, int TripId, int SeatNumber, DateTime PaidAtUtc);
}
