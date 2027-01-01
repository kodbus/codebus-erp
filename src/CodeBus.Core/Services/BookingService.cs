using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// حجز وإلغاء التذاكر.
/// الحجز كله داخل معاملة واحدة: تذكرة + إشغال كرسي + حركة خزينة + سجل تدقيق.
/// والقيد الفريد على (الرحلة، رقم الكرسي) هو الحكم الأخير: لو حاول جهازان نفس الكرسي في نفس اللحظة
/// ينجح واحد فقط، والآخر تُرفض محاولته بقيد قاعدة البيانات لا بفحص في الذاكرة.
/// </summary>
public class BookingService
{
    private const int MaxAttempts = 8;
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    /// <summary>تنبيه المالك على الحركة الحساسة (الفكرة ٢). اختياري حتى لا تتأثر الاختبارات القائمة.</summary>
    private readonly AlertService? _alerts;
    /// <summary>قفل اليوم بعد التقفيل (الفكرة ٤). اختياري.</summary>
    private readonly DayLockService? _dayLocks;

    public BookingService(CodeBusDbContext db, IAppClock clock, AuditService audit, AlertService? alerts = null,
        DayLockService? dayLocks = null)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _alerts = alerts;
        _dayLocks = dayLocks;
    }

    /// <summary>أسباب الخصم الجاهزة (أمر المالك ٢٨ ديسمبر) — «أخرى» تحتاج نصًّا حرًّا.</summary>
    public static readonly string[] DiscountReasons = { "زبون دائم", "عرض", "تعويض تأخير", "خطأ سابق", "أخرى" };

    /// <summary>يطابق السبب مع القائمة الجاهزة، ويقبل النص الحر فقط عند «أخرى». أي شيء آخر = بلا سبب.</summary>
    public static string? NormalizeDiscountReason(string? raw)
    {
        var t = (raw ?? string.Empty).Trim();
        if (t.Length == 0) return null;
        if (t.Length > 120) t = t[..120];
        var exact = DiscountReasons.FirstOrDefault(r => string.Equals(r, t, StringComparison.Ordinal));
        if (exact is not null && exact != "أخرى") return exact;
        if (t.StartsWith("أخرى", StringComparison.Ordinal))
        {
            var rest = t.Length > 4 ? t[4..].TrimStart(':', ' ', '-', '—').Trim() : string.Empty;
            return rest.Length >= 3 ? "أخرى: " + rest : null;
        }
        return null;
    }

    public async Task<OperationResult<Ticket>> BookSeatAsync(BookSeatRequest request, Actor actor, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<Ticket>.Fail("ليس لديك صلاحية حجز التذاكر.", "forbidden");

        var passenger = (request.PassengerName ?? string.Empty).Trim();
        if (passenger.Length < 3)
            return OperationResult<Ticket>.Fail("اسم الراكب مطلوب (٣ أحرف على الأقل).", "invalid_name");
        // عيب ٣١ ديسمبر (فحص الضغط): اسم أطول من عمود قاعدة البيانات (128) كان يرمي استثناءً ويعيد 500.
        // حدّ ١٢٠ يترك هامشًا، والرسالة عربية واضحة بدل صفحة خطأ.
        if (passenger.Length > 120)
            return OperationResult<Ticket>.Fail("اسم الراكب أطول من المسموح (١٢٠ حرفًا) — اختصره وأعد المحاولة.", "name_too_long");
        if (request.SeatNumber <= 0)
            return OperationResult<Ticket>.Fail("رقم الكرسي غير صحيح.", "invalid_seat");

        var last = OperationResult<Ticket>.Fail("تعذّر إتمام الحجز الآن، أعد المحاولة.", "retry");

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                return await BookOnceAsync(request, passenger, actor, ct);
            }
            catch (Exception ex) when (DbErrors.IsUniqueViolation(ex))
            {
                // جهاز آخر حجز الكرسي أولًا. القيد في قاعدة البيانات منع التكرار.
                _db.ChangeTracker.Clear();
                return OperationResult<Ticket>.Fail(SeatTakenMessage(request.SeatNumber), "seat_taken");
            }
            catch (Exception ex) when (DbErrors.IsTransientLock(ex) && attempt < MaxAttempts)
            {
                _db.ChangeTracker.Clear();
                last = OperationResult<Ticket>.Fail("الخدمة مشغولة الآن بحجز آخر، أعد المحاولة بعد لحظات.", "busy");
                await Task.Delay(20 * attempt + Random.Shared.Next(0, 40), ct);
            }
        }

        return last;
    }

    /// <summary>بيع عدة تذاكر في عملية واحدة (القديمة: sellForm بعدد تذاكر وخانات مقاعد).</summary>
    public async Task<OperationResult<IReadOnlyList<Ticket>>> BookManyAsync(BookSeatRequest request, Actor actor, CancellationToken ct = default)
    {
        var seats = new List<int>();
        if (!string.IsNullOrWhiteSpace(request.SeatList))
        {
            foreach (var part in request.SeatList!.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(part.Trim(), out var n) && n > 0) seats.Add(n);
        }
        else if (request.SeatNumber > 0)
        {
            for (var i = 0; i < Math.Max(1, request.Count); i++) seats.Add(request.SeatNumber + i);
        }

        var wantedCount = Math.Max(1, request.Count);

        // لم يُختر أي مقعد من الخريطة: تُوزَّع التذاكر تلقائيًا على أول المقاعد المتاحة بعدد «عدد التذاكر».
        if (seats.Count == 0)
        {
            var capacity = await _db.Trips.Where(t => t.Id == request.TripId).Select(t => t.SeatCapacity).FirstOrDefaultAsync(ct);
            if (capacity <= 0)
                return OperationResult<IReadOnlyList<Ticket>>.Fail("الرحلة غير موجودة.", "trip_not_found");
            var taken = await _db.SeatAllocations.AsNoTracking().Where(a => a.TripId == request.TripId)
                .Select(a => a.SeatNumber).ToListAsync(ct);
            var takenSet = taken.ToHashSet();
            // لا مقعد مختار: يبدأ التوزيع من الكرسي المطلوب إن وُجد، ثم تصاعديًا بعده.
            var start = request.SeatNumber > 0 ? request.SeatNumber : 1;
            if (start > capacity) start = 1;
            var free = Enumerable.Range(start, Math.Max(0, capacity - start + 1))
                .Where(n => !takenSet.Contains(n)).Take(wantedCount).ToList();
            if (free.Count < wantedCount)
                return OperationResult<IReadOnlyList<Ticket>>.Fail(
                    $"المقاعد المتاحة من الكرسي {start} تصاعديًا {free.Count} فقط، والمطلوب {wantedCount}. قلّل عدد التذاكر.", "not_enough_seats");
            seats = free;
        }
        else if (seats.Count < wantedCount)
        {
            // ما اختاره المستخدم يبقى كما هو، وتُضاف المقاعد التالية له تصاعديًا فقط.
            var capacity = await _db.Trips.Where(t => t.Id == request.TripId).Select(t => t.SeatCapacity).FirstOrDefaultAsync(ct);
            var taken = await _db.SeatAllocations.AsNoTracking().Where(a => a.TripId == request.TripId)
                .Select(a => a.SeatNumber).ToListAsync(ct);
            var takenSet = taken.ToHashSet();
            var anchorSeat = seats.Max();
            var need = wantedCount - seats.Count;
            var fill = Enumerable.Range(anchorSeat + 1, Math.Max(0, capacity - anchorSeat))
                .Where(n => !takenSet.Contains(n) && !seats.Contains(n)).Take(need).ToList();
            if (fill.Count < need)
                return OperationResult<IReadOnlyList<Ticket>>.Fail(
                    $"لا تكفي المقاعد المتاحة بعد الكرسي {anchorSeat}: المتاح {fill.Count} والمطلوب {need}. حرّر مقاعد أو قلّل العدد.", "not_enough_seats");
            seats.AddRange(fill);
        }
        if (seats.Distinct().Count() != seats.Count)
            return OperationResult<IReadOnlyList<Ticket>>.Fail("رقم كرسي مكرر داخل نفس الحجز.", "dup_seat");
        if (seats.Count > 20)
            return OperationResult<IReadOnlyList<Ticket>>.Fail("أقصى عدد تذاكر في العملية الواحدة ٢٠.", "too_many");

        var count = seats.Count;
        var group = "G" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var discTotal = decimal.Round(Math.Max(0m, request.Discount), 2);
        var paidTotal = request.PaidCash is null && request.PaidWallet is null
            && request.PaidInsta is null && request.PaidSub is null ? request.PaidAmount : null;
        var cashTotal = request.PaidCash;
        var walletTotal = request.PaidWallet;
        var instaTotal = request.PaidInsta;
        var subTotal = request.PaidSub;

        // تقسيم كل خانة على عدد التذاكر بالتساوي، وآخر تذكرة تأخذ الباقي حتى لا يضيع قرش.
        decimal? PartOf(decimal? total, int index)
            => total is null ? null
                : (index == count - 1
                    ? total.Value - decimal.Round(total.Value / count, 2) * (count - 1)
                    : decimal.Round(total.Value / count, 2));

        var made = new List<Ticket>();
        for (var i = 0; i < count; i++)
        {
            var discPart = i == count - 1 ? discTotal - (discTotal / count) * (count - 1) : decimal.Round(discTotal / count, 2);
            var paidPart = PartOf(paidTotal, i);
            var one = new BookSeatRequest
            {
                TripId = request.TripId,
                SeatNumber = seats[i],
                PassengerName = request.PassengerName,
                PassengerPhone = request.PassengerPhone,
                PaidAmount = paidPart,
                PaidCash = PartOf(cashTotal, i),
                PaidWallet = PartOf(walletTotal, i),
                PaidInsta = PartOf(instaTotal, i),
                PaidSub = PartOf(subTotal, i),
                IsFree = request.IsFree,
                BagAmount = i == 0 ? decimal.Round(Math.Max(0m, request.BagAmount), 2) : 0m,
                WalletLast4 = request.WalletLast4,
                IsFemale = request.IsFemale,
                BoardStationId = request.BoardStationId,
                AlightStationId = request.AlightStationId,
                Bags = request.Bags,
                Discount = discPart,
                // أمر المالك ٢٨ ديسمبر: سبب الخصم يسري على كل تذكرة في البيع الجماعي، وإلا رُفض التوزيع.
                DiscountReason = request.DiscountReason,
                PayMethod = request.PayMethod,
                Note = request.Note,
                BoardingTime = request.BoardingTime,
                AgentId = request.AgentId,
                Group = group
            };
            var result = await BookSeatAsync(one, actor, ct);
            if (!result.Succeeded || result.Value is null)
            {
                // تراجع: إلغاء ما صدر في هذه العملية حتى لا يبقى حجز ناقص.
                foreach (var t in made)
                    await CancelTicketAsync(t.Id, "إلغاء تلقائي: تعذّر إتمام حجز متعدد", actor, ct);
                return OperationResult<IReadOnlyList<Ticket>>.Fail(result.Error, result.Code);
            }
            made.Add(result.Value);
        }

        if (made.Count > 0)
            LiveHint.Send($"trip:{made[0].TripId}:seat:{string.Join(",", made.Select(x => x.SeatNumber))}");

        // تنبيه المالك: خصم فوق العتبة المحددة في الإعدادات (الفكرة ٢).
        if (_alerts is not null && made.Count > 0)
        {
            try
            {
                var threshold = await _alerts.DiscountThresholdAsync(ct);
                var basePrice = made.Sum(t => t.Price);
                var discount = made.Sum(t => t.Discount);
                if (discount > 0 && basePrice > 0)
                {
                    var percent = AlertService.DiscountPercent(basePrice, discount);
                    if (percent >= threshold)
                        await _alerts.RaiseAsync("discount", "خصم كبير على تذاكر",
                            $"{made.Count} تذكرة — الخصم {Fmt.Money(discount)} من {Fmt.Money(basePrice)} ({percent:0.##}٪) — العتبة {threshold:0.##}٪ — بواسطة {actor.UserName}.",
                            actor, "Trip", made[0].TripId.ToString(), ct);
                }
            }
            catch { /* التنبيه لا يُسقط الحجز */ }
        }
        return OperationResult<IReadOnlyList<Ticket>>.Ok(made);
    }

    /// <summary>
    /// البند ١٨ (أمر المالك ٢٦ ديسمبر): حجز الذهاب والعودة معًا في خطوة واحدة.
    /// تذكرة على رحلة الذهاب وأخرى على رحلة العودة، في مجموعة واحدة، والمدفوع والخصم
    /// يُوزَّعان بنسبة سعر كل رحلة. إن تعذّرت الثانية أُلغيت الأولى فورًا فلا يبقى حجز ناقص.
    /// </summary>
    public async Task<OperationResult<RoundTripResult>> BookRoundTripAsync(RoundTripRequest request, Actor actor, CancellationToken ct = default)
    {
        var outReq = request.Out;
        var retReq = request.Return;

        if (outReq.TripId <= 0 || retReq.TripId <= 0)
            return OperationResult<RoundTripResult>.Fail("اختر رحلة الذهاب ورحلة العودة.", "trip_required");
        if (outReq.TripId == retReq.TripId)
            return OperationResult<RoundTripResult>.Fail("رحلة العودة يجب أن تكون رحلة أخرى غير رحلة الذهاب.", "same_trip");
        if (outReq.SeatNumber <= 0 || retReq.SeatNumber <= 0)
            return OperationResult<RoundTripResult>.Fail("اختر مقعدًا في رحلة الذهاب ومقعدًا في رحلة العودة.", "seat_required");
        var passenger = (outReq.PassengerName ?? string.Empty).Trim();
        if (passenger.Length < 3)
            return OperationResult<RoundTripResult>.Fail("اسم الراكب مطلوب (٣ أحرف على الأقل).", "invalid_name");
        if (passenger.Length > 120)
            return OperationResult<RoundTripResult>.Fail("اسم الراكب أطول من المسموح (١٢٠ حرفًا) — اختصره وأعد المحاولة.", "name_too_long");

        var legs = await _db.Trips.AsNoTracking()
            .Where(t => t.Id == outReq.TripId || t.Id == retReq.TripId)
            .Select(t => new { t.Id, t.DepartureAtUtc, t.TicketPrice })
            .ToListAsync(ct);
        var outTrip = legs.FirstOrDefault(t => t.Id == outReq.TripId);
        var retTrip = legs.FirstOrDefault(t => t.Id == retReq.TripId);
        if (outTrip is null || retTrip is null)
            return OperationResult<RoundTripResult>.Fail("إحدى الرحلتين غير موجودة.", "trip_not_found");
        if (retTrip.DepartureAtUtc <= outTrip.DepartureAtUtc)
            return OperationResult<RoundTripResult>.Fail(
                $"موعد رحلة العودة ({Fmt.DateTime12(retTrip.DepartureAtUtc)}) ليس بعد رحلة الذهاب ({Fmt.DateTime12(outTrip.DepartureAtUtc)}). اختر عودة بعد الذهاب.",
                "return_before_out");

        // سعر كل رحلة: المعدَّل يدويًا إن أُرسل، وإلا سعر الرحلة.
        var outPrice = Math.Max(0m, outReq.Price ?? outTrip.TicketPrice);
        var retPrice = Math.Max(0m, retReq.Price ?? retTrip.TicketPrice);
        var sum = outPrice + retPrice;
        var outShare = sum <= 0m ? 0.5m : decimal.Round(outPrice / sum, 4);
        if (outShare < 0m) outShare = 0m;
        if (outShare > 1m) outShare = 1m;

        // تقسيم خانة واحدة على الرحلتين: العودة تأخذ الباقي حتى لا يضيع قرش.
        (decimal? Out, decimal? Ret) Split(decimal? total)
            => total is null
                ? (null, null)
                : (decimal.Round(total.Value * outShare, 2), total.Value - decimal.Round(total.Value * outShare, 2));

        var cash = Split(outReq.PaidCash);
        var wallet = Split(outReq.PaidWallet);
        var insta = Split(outReq.PaidInsta);
        var sub = Split(outReq.PaidSub);
        var paid = Split(outReq.PaidAmount);
        var disc = Split(outReq.Discount);

        var group = "R" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

        BookSeatRequest Leg(BookSeatRequest src, decimal? c, decimal? w, decimal? i, decimal? su, decimal? p, decimal? d, string leg)
            => new()
            {
                TripId = src.TripId,
                SeatNumber = src.SeatNumber,
                PassengerName = passenger,
                PassengerPhone = src.PassengerPhone ?? outReq.PassengerPhone,
                Price = src.Price,
                Discount = d ?? 0m,
                PaidAmount = p,
                PaidCash = c,
                PaidWallet = w,
                PaidInsta = i,
                PaidSub = su,
                PayMethod = src.PayMethod,
                IsFree = src.IsFree,
                BagAmount = leg == "out" ? Math.Max(0m, outReq.BagAmount) : Math.Max(0m, retReq.BagAmount),
                Bags = src.Bags,
                WalletLast4 = src.WalletLast4,
                IsFemale = src.IsFemale,
                BoardStationId = src.BoardStationId,
                AlightStationId = src.AlightStationId,
                BoardingTime = src.BoardingTime,
                Note = src.Note,
                AgentId = src.AgentId,
                CashBoxId = src.CashBoxId,
                ForFamily = src.ForFamily,
                Count = 1,
                Group = group
            };

        var first = await BookSeatAsync(Leg(outReq, cash.Out, wallet.Out, insta.Out, sub.Out, paid.Out, disc.Out, "out"), actor, ct);
        if (!first.Succeeded || first.Value is null)
            return OperationResult<RoundTripResult>.Fail(first.Error, first.Code);

        var second = await BookSeatAsync(Leg(retReq, cash.Ret, wallet.Ret, insta.Ret, sub.Ret, paid.Ret, disc.Ret, "ret"), actor, ct);
        if (!second.Succeeded || second.Value is null)
        {
            await CancelTicketAsync(first.Value.Id, "إلغاء تلقائي: تعذّر حجز رحلة العودة", actor, ct);
            return OperationResult<RoundTripResult>.Fail(second.Error, second.Code);
        }

        LiveHint.Send($"trip:{first.Value.TripId}:seat:{first.Value.SeatNumber}");
        LiveHint.Send($"trip:{second.Value.TripId}:seat:{second.Value.SeatNumber}");

        return OperationResult<RoundTripResult>.Ok(new RoundTripResult
        {
            OutTicket = first.Value,
            ReturnTicket = second.Value,
            Group = group,
            TotalPrice = outPrice + retPrice,
            TotalPaid = (cash.Out ?? 0m) + (cash.Ret ?? 0m) + (wallet.Out ?? 0m) + (wallet.Ret ?? 0m)
                        + (insta.Out ?? 0m) + (insta.Ret ?? 0m) + (sub.Out ?? 0m) + (sub.Ret ?? 0m)
                        + (paid.Out ?? 0m) + (paid.Ret ?? 0m)
        });
    }

    /// <summary>آخر ٤ أرقام من رقم المحوّل: أرقام فقط، وأقصى ٤.</summary>
    public static string? NormalizeLast4(string? raw)
    {
        var digits = new string((raw ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length == 0) return null;
        return digits.Length <= 4 ? digits : digits[^4..];
    }

    public static string SeatTakenMessage(int seatNumber)
        => $"الكرسي رقم {seatNumber} محجوز بالفعل في هذه الرحلة. اختر كرسيًا آخر.";

    /// <summary>ترتيب المحطات في الخط — أساس حساب تقاطع أجزاء الخط. يُقرأ مرة واحدة لكل عملية بيع.</summary>
    private async Task<IReadOnlyDictionary<int, int>> StationOrdersAsync(CancellationToken ct)
    {
        var rows = await _db.Stations.AsNoTracking().Select(st => new { st.Id, st.Order }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.Order);
    }

    /// <summary>
    /// وضع القراءة فقط التلقائي (البند ٣، أمر المالك ٣١ ديسمبر): يُقرأ من الجدول مباشرة حتى يسري
    /// على كل مسارات البيع (الشاشة، الحجز الإلكتروني، طلبات المقاعد) لا على شاشة واحدة.
    /// </summary>
    private async Task<OfficeReadOnly?> ReadOnlyBlockAsync(int officeId, CancellationToken ct)
    {
        if (officeId <= 0) return null;
        try
        {
            return await _db.OfficeReadOnlys.AsNoTracking()
                .Where(r => r.OfficeId == officeId && r.ReleasedAtUtc == null)
                .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        }
        catch
        {
            // الجدول لم يُنشأ بعد على قاعدة قديمة: لا يُسقط البيع بسبب الفحص نفسه.
            return null;
        }
    }

    private async Task<OperationResult<Ticket>> BookOnceAsync(BookSeatRequest request, string passenger, Actor actor, CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == request.TripId, ct);
        if (trip is null)
            return OperationResult<Ticket>.Fail("الرحلة غير موجودة.", "trip_not_found");
        // الوصول: مكتب الرحلة، أو مكتب مشترك، أو مكتب له نطاق مقاعد مخصَّص في هذه الرحلة،
        // أو مكتب أُفتح له هذا الكرسي بعينه في سوق المقاعد.
        var myOffice = actor.OfficeId ?? 0;
        var shared = TripService.SharedOf(trip.SharedOfficesJson);
        var alloc = TripService.AllocOf(trip.SeatAllocJson, myOffice);
        var hasAlloc = !string.IsNullOrWhiteSpace(trip.SeatAllocJson);

        // سوق المقاعد (قرار المالك ٢٥ ديسمبر): كرسي مفتوح لمكتب آخر يبيعه ذلك المكتب وحده،
        // والتذكرة والخزنة والقيد كلها لمكتب المكتب الذي باع — ولا سطر مالي لمكتب الرحلة.
        var delegation = await new SeatMarketService(_db, _audit, _clock).OpenForSeatAsync(trip.Id, request.SeatNumber, ct);
        var delegatedToMe = delegation is not null && myOffice == delegation.ToOfficeId;
        if (delegation is not null && !actor.SeesAllOffices && !delegatedToMe)
            return OperationResult<Ticket>.Fail(
                $"هذا الكرسي مُفتح لمكتب آخر ({delegation.ToOfficeName}) — لا يُباع من مكتبك.", "seat_delegated");

        if (!actor.CanAccessOffice(trip.OfficeId) && !shared.Contains(myOffice) && alloc is null && !delegatedToMe)
            return OperationResult<Ticket>.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");

        // توزيع المقاعد بين المكاتب: كل مكتب يبيع داخل نطاقه فقط، ولا بيع لمكتب بلا نطاق.
        // الكرسي المُفتح لمكتبي استثناء: أُذن لي ببيعه بعينه.
        if (hasAlloc && !delegatedToMe)
        {
            if (alloc is null)
                return OperationResult<Ticket>.Fail("هذه الرحلة موزَّعة على مكاتب، ومكتبك ليس له نطاق مقاعد فيها.", "seat_not_in_range");
            if (request.SeatNumber < alloc.Value.From || request.SeatNumber > alloc.Value.To)
                return OperationResult<Ticket>.Fail($"مكتبك يبيع المقاعد {alloc.Value.From} إلى {alloc.Value.To} في هذه الرحلة فقط.", "seat_not_in_range");
        }
        if (trip.Status != TripStatus.Scheduled)
            return OperationResult<Ticket>.Fail($"لا يمكن الحجز: الرحلة {trip.Status.Ar()}.", "trip_closed");
        // قاعدة المالك ٣١ ديسمبر: البيع يستمر حتى ٥ صباح اليوم التالي للانطلاق (قابل للتعديل)، وبعدها لا إصدار.
        var cutoffHour = await SaleWindow.CutoffHourAsync(new SettingsService(_db), ct);
        if (!SaleWindow.IsOpen(trip.DepartureAtUtc, cutoffHour, _clock.UtcNow))
            return OperationResult<Ticket>.Fail(SaleWindow.ClosedMessage(trip.DepartureAtUtc, cutoffHour), "trip_departed");
        if (request.SeatNumber > trip.SeatCapacity)
            return OperationResult<Ticket>.Fail($"رقم الكرسي يجب أن يكون بين ١ و {trip.SeatCapacity}.", "seat_out_of_range");

        // مقاعد العائلات/النساء (أمر المالك ٢٥ ديسمبر): لا تُباع إلا بتأشيرة عائلة/سيدة،
        // والخيار مطفأ افتراضيًا فلا يمسّ أي رحلة لم يفعّله المالك.
        if (FamilySeatService.IsFamilySeat(trip, request.SeatNumber) && !request.ForFamily)
            return OperationResult<Ticket>.Fail(
                $"الكرسي {request.SeatNumber} محجوز للعائلات/النساء في هذه الرحلة — لا يُباع إلا بتأشيرة عائلة أو سيدة.",
                "family_seat");

        // أجزاء الخط (أمر المالك ٣٠ ديسمبر): الكرسي يُقفل على الجزء المبيع فقط.
        // جزء ناقص المحطتين (أو محطة بلا ترتيب) يقفل الخط كله كما كان قبل اليوم.
        var reqFrom = request.BoardStationId is > 0 ? request.BoardStationId : (int?)null;
        var reqTo = request.AlightStationId is > 0 ? request.AlightStationId : (int?)null;
        var seatAllocs = await _db.SeatAllocations.AsNoTracking()
            .Where(a => a.TripId == trip.Id && a.SeatNumber == request.SeatNumber)
            .Select(a => new { a.FromStationId, a.ToStationId }).ToListAsync(ct);
        if (seatAllocs.Count > 0)
        {
            var orders = await StationOrdersAsync(ct);
            if (seatAllocs.Any(a => SegmentSeat.Overlaps(reqFrom, reqTo, a.FromStationId, a.ToStationId, orders)))
                return OperationResult<Ticket>.Fail(SeatTakenMessage(request.SeatNumber), "seat_taken");
        }

        // الممتلئ يُحسب بعدد الكراسي المشغولة لا بعدد التخصيصات: الكرسي الواحد قد يُباع على جزأين.
        var takenCount = (await _db.SeatAllocations.Where(a => a.TripId == trip.Id)
            .Select(a => a.SeatNumber).Distinct().ToListAsync(ct)).Count;
        if (takenCount >= trip.SeatCapacity)
            return OperationResult<Ticket>.Fail("لا توجد كراسي متاحة في هذه الرحلة.", "trip_full");

        // وقت الإصدار الأصلي للحجز بلا اتصال (إن وُجد) وإلا وقت الخادم.
        var now = request.IssuedAtUtc is { } issued && issued <= _clock.UtcNow.AddMinutes(10) ? issued : _clock.UtcNow;
        // الدفع الجزئي: المدفوع الآن لا يتجاوز السعر ولا يكون سالبًا، والباقي يبقى متبقيًا على الراكب.
        // سعر التذكرة: سعر الرحلة، ويعدّله من له صلاحية مالية كما في القديمة (FIN).
        var unitPrice = trip.TicketPrice;
        if (request.Price is > 0 && Permissions.Has(actor.Role, Capability.ViewTreasury))
            unitPrice = decimal.Round(request.Price.Value, 2);
        // البند ٦٦: الموسم — إن كانت الرحلة داخل موسم فعّال تغيّر سعرها بنسبته (بلا جمع موسمين).
        // السعر الذي يعدّله المدير يدويًا (request.Price) يبقى كما هو ولا يمسّه الموسم.
        decimal? seasonPrice = null;
        string? seasonName = null;
        if (request.Price is not > 0)
        {
            var season = await new SeasonService(_db, _clock).EffectivePriceAsync(unitPrice, trip.DepartureAtUtc, ct);
            if (season.SeasonName is not null)
            {
                seasonPrice = season.Price;
                seasonName = season.SeasonName;
                unitPrice = season.Price;
            }
        }
        var discount = decimal.Round(Math.Max(0m, Math.Min(request.Discount, unitPrice)), 2);
        // أمر المالك ٢٨ ديسمبر: لا خصم بلا سبب من قائمة جاهزة — ولا يمسّ ذلك سقف الخصم ولا موافقة المدير فوقه.
        var discReason = NormalizeDiscountReason(request.DiscountReason);
        if (discount > 0 && discReason is null)
            return OperationResult<Ticket>.Fail(
                $"الخصم {Fmt.Money(discount)} يحتاج سببًا: اختر من القائمة (زبون دائم · عرض · تعويض تأخير · خطأ سابق) أو اكتب السبب عند «أخرى».",
                "discount_reason_required");

        // خصم فئة العميل/قائمة الأسعار (البند ٣٣): يُطبَّق تلقائيًا فقط إذا كان للعميل فئة أو قائمة أسعار.
        // عميل بلا فئة ⇒ لا خصم ولا سطر. والحد الأقصى للخصم (إن كان مضبوطًا) يوقف البيع عند التجاوز.
        var autoPercent = await CustomerDiscountPercentAsync(request.PassengerPhone, ct);
        var categoryDiscount = autoPercent > 0 && !request.IsFree
            ? decimal.Round(unitPrice * autoPercent / 100m, 2) : 0m;
        if (discount <= 0 && categoryDiscount > 0)
            discount = categoryDiscount;
        // تجاوز خصم الفئة يدويًا (قرار المالك ٥): يُسمح به، ويُسجَّل سطر تدقيق بالفرق ومن فعله.
        else if (categoryDiscount > 0 && discount > 0 && discount != categoryDiscount)
            _audit.Log(actor, "تجاوز خصم فئة العميل", "Ticket", "-",
                $"راكب {request.PassengerPhone} — خصم الفئة {autoPercent}٪ ({Fmt.Money(categoryDiscount)}) ⇒ خصم يدوي {Fmt.Money(discount)} على رحلة {trip.Code} مقعد {request.SeatNumber}");
        // قرار المالك ٢٦ ديسمبر: أُلغي الكوبون من شاشة البيع نهائيًا — الخصم خانة واحدة مباشرة.
        // بيانات الكوبونات القديمة تبقى في القاعدة بلا استخدام هنا، ولا تُحذف.
        string? couponCode = null;
        decimal couponDiscount = 0m;
        string? approvedByName = null;
        int? approvedId = null;
        var capRaw = await new SettingsService(_db).GetAsync(SettingsService.SalesMaxDiscountPercent, "", ct);
        if (decimal.TryParse(capRaw, out var capPercent) && capPercent > 0 && unitPrice > 0)
        {
            var capAmount = decimal.Round(unitPrice * capPercent / 100m, 2);
            if (discount > capAmount + 0.004m)
            {
                // موافقة المدير على هذه العملية بالذات: تُتحقّق وتُستهلك مرة واحدة، وإلا يُرفض البيع.
                if (request.ApprovalId is int approvalId)
                {
                    var approvals = new DiscountApprovalService(_db, _audit, _clock);
                    var (okApproval, approver) = await approvals.ConsumeAsync(approvalId, trip.Id, request.SeatNumber, unitPrice, discount, ct);
                    if (!okApproval)
                        return OperationResult<Ticket>.Fail(approver, "discount_approval_invalid");
                    approvedByName = approver;
                    approvedId = approvalId;
                }
                else
                {
                    return OperationResult<Ticket>.Fail(
                        $"الخصم {Fmt.Money(discount)} يتجاوز الحد الأقصى المسموح ({Fmt.Int((int)capPercent)}٪ = {Fmt.Money(capAmount)}) — يحتاج موافقة المدير. اطلب موافقة من شاشة «موافقات الخصم» ثم أعد الإصدار.",
                        "discount_over_limit");
                }
            }
        }
        // تذكرة مجانية (طلب المالك): السعر والخصم والمدفوع صفر، وبلا حركة خزينة ولا قيد.
        if (request.IsFree)
        {
            unitPrice = 0m;
            discount = 0m;
        }
        var netPrice = unitPrice - discount;

        // أمر المالك ٣٠ ديسمبر: حدّ ائتمان الوكيل عند البيع. الفحص **قبل أي كتابة**: لا تذكرة ولا مقعد ولا خزينة.
        // يمنع البيع إن كان رصيد محفظة الوكيل بعد الخصم سينزل تحت الحدّ، ويعرض الأربعة: الحد · الرصيد · المطلوب · الفرق.
        if (request.AgentId is int agentIdForCredit && agentIdForCredit > 0)
        {
            var credit = await new AgentWalletService(_db, _clock, _audit).CheckCreditAsync(agentIdForCredit, netPrice, ct);
            if (credit.Blocked)
            {
                if (!(request.AllowOverCredit && actor.Role == Role.Owner))
                    return OperationResult<Ticket>.Fail(
                        $"حدّ ائتمان الوكيل «{credit.AgentName}» يمنع البيع — الحد {Fmt.Money(credit.Limit ?? 0m)} · " +
                        $"الرصيد الحالي {Fmt.Money(credit.Balance)} · المبلغ المطلوب {Fmt.Money(credit.Required)} · " +
                        $"الفرق {Fmt.Money(credit.Gap)}. المالك وحده يستطيع التجاوز، من خانة «تجاوز حدّ الائتمان».",
                        "agent_credit_limit");
                _audit.Log(actor, "تجاوز حدّ ائتمان وكيل عند البيع", "BookingAgent", agentIdForCredit.ToString(),
                    $"{credit.AgentName} — الحد {Fmt.Money(credit.Limit ?? 0m)} · الرصيد {Fmt.Money(credit.Balance)} · " +
                    $"المطلوب {Fmt.Money(credit.Required)} · الفرق {Fmt.Money(credit.Gap)} · الرصيد بعد البيع {Fmt.Money(credit.After)}");
                await _db.SaveChangesAsync(ct);
            }
        }
        // الشنط (طلب المالك): مبلغ محصّل يُضاف إلى الإجمالي، وصفر في التذكرة المجانية.
        var bagAmount = request.IsFree ? 0m : decimal.Round(Math.Max(0m, request.BagAmount), 2);
        if (request.IsFree) bagAmount = 0m;
        // الدفع بأربع خانات: نقدي + محفظة + إنستاباي + اشتراك. المدفوع كله مجموعها، والمتبقي = الصافي − المجموع.
        decimal paidCash, paidWallet, paidInsta, paidSub;
        if (request.PaidCash is not null || request.PaidWallet is not null
            || request.PaidInsta is not null || request.PaidSub is not null)
        {
            paidCash = decimal.Round(Math.Max(0m, request.PaidCash ?? 0m), 2);
            paidWallet = decimal.Round(Math.Max(0m, request.PaidWallet ?? 0m), 2);
            paidInsta = decimal.Round(Math.Max(0m, request.PaidInsta ?? 0m), 2);
            paidSub = decimal.Round(Math.Max(0m, request.PaidSub ?? 0m), 2);
        }
        else
        {
            // الدفع من محفظة الراكب لا يُضاف فوق «المدفوع الافتراضي = كامل السعر».
            var legacyDefault = (request.PaidFromWallet ?? 0m) > 0 ? 0m : netPrice;
            var legacy = request.PaidAmount is null ? legacyDefault : decimal.Round(request.PaidAmount.Value, 2);
            var legacyMethod = (request.PayMethod ?? "cash").Trim().ToLowerInvariant();
            paidCash = legacyMethod is "wallet" or "insta" or "sub" ? 0m : legacy;
            paidWallet = legacyMethod == "wallet" ? legacy : 0m;
            paidInsta = legacyMethod == "insta" ? legacy : 0m;
            paidSub = legacyMethod == "sub" ? legacy : 0m;
        }
        if (request.IsFree)
        {
            paidCash = paidWallet = paidInsta = paidSub = 0m;
        }
        var paid = decimal.Round(paidCash + paidWallet + paidInsta + paidSub, 2);
        // الدفع من رصيد محفظة الراكب (طلب المالك ٢٦ ديسمبر): يُضاف إلى المدفوع، ويُخصم من المحفظة
        // بعد حفظ التذكرة، ولا يُسمح به إن لم يكفِ الرصيد — قبل أي كتابة.
        var fromWallet = decimal.Round(Math.Max(0m, request.PaidFromWallet ?? 0m), 2);
        WalletService? walletSvc = null;
        if (fromWallet > 0)
        {
            if (request.IsFree) return OperationResult<Ticket>.Fail("التذكرة المجانية لا تُدفع من المحفظة.", "wallet_on_free");
            walletSvc = new WalletService(_db, _audit, _clock);
            var w = await walletSvc.FindAsync(request.PassengerPhone, ct);
            if (w is null) return OperationResult<Ticket>.Fail("لا توجد محفظة لهذا الرقم.", "wallet_missing");
            var available = await walletSvc.BalanceAsync(w.Id, ct);
            if (fromWallet > available)
                return OperationResult<Ticket>.Fail($"الرصيد المتاح {Fmt.Money(available)} لا يكفي لخصم {Fmt.Money(fromWallet)}.", "wallet_insufficient");
            paid = decimal.Round(paid + fromWallet, 2);
        }
        // طريقة الدفع المسجلة: الطريقة الوحيدة المستخدمة، أو mixed عند الخلط، أو المختارة بلا مبلغ (تذكرة اشتراك).
        var usedMethods = new List<string>(4);
        if (paidCash > 0) usedMethods.Add("cash");
        if (paidWallet > 0) usedMethods.Add("wallet");
        if (paidInsta > 0) usedMethods.Add("insta");
        if (paidSub > 0) usedMethods.Add("sub");
        // الدفع من محفظة الراكب طريقة مستقلة (قرار main ٢٦ ديسمبر) — تظهر منفصلة في تقارير طرق الدفع.
        if (fromWallet > 0) usedMethods.Add("wallet_balance");
        var payMethod = usedMethods.Count > 1 ? "mixed"
            : usedMethods.Count == 1 ? usedMethods[0]
            : (string.IsNullOrWhiteSpace(request.PayMethod) ? "cash" : request.PayMethod!.Trim().ToLowerInvariant());
        if (paid < 0) return OperationResult<Ticket>.Fail("المبلغ المدفوع لا يكون سالبًا.", "invalid_paid");
        if (paid > netPrice + bagAmount)
            return OperationResult<Ticket>.Fail($"المدفوع أكبر من الإجمالي ({Fmt.Money(netPrice + bagAmount)}).", "overpaid");

        var number = $"T-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        // مكتب المحطة (قرار المالك ٢٥ ديسمبر): أي بيع من محطة لها مكتب خاص بها يُنسب بكامله
        // (التذكرة + الخزنة + القيد) إلى مكتب تلك المحطة. المحطة التي لا مكتب لها تبقى كما هي اليوم.
        int? boardOfficeId = null;
        if (request.BoardStationId is int boardStation && boardStation > 0)
        {
            var stationOffice = await _db.Stations.AsNoTracking()
                .Where(s => s.Id == boardStation).Select(s => s.OfficeId).FirstOrDefaultAsync(ct);
            if (stationOffice is > 0) boardOfficeId = stationOffice;
        }
        var ticketOfficeId = delegation?.ToOfficeId ?? boardOfficeId ?? trip.OfficeId;
        // وضع القراءة فقط التلقائي (البند ٣، أمر المالك ٣١ ديسمبر): البيع مغلق على المكتب الذي يبيع،
        // والقراءة والطباعة والإلغاء تعمل كما هي. الفتح بيد المالك من شاشة المكاتب.
        var readOnly = await ReadOnlyBlockAsync(ticketOfficeId, ct);
        if (readOnly is not null)
            return OperationResult<Ticket>.Fail(
                $"البيع مغلق على مكتب {readOnly.OfficeName} — وضع قراءة فقط (فرق {Fmt.Money(readOnly.DiffAmount)} في يوم {readOnly.Day}). " +
                "القراءة والطباعة تعملان، وفتح البيع بيد المالك.", "read_only");
        // حجز الراكب نفسه على الرحلة نفسها يُضم إلى حجزه القائم (نفس الاسم والهاتف)،
        // فيصير كل مقاعده حجزًا واحدًا يُلغى كله بضغطة واحدة كما أمر المالك.
        var groupKey = string.IsNullOrWhiteSpace(request.Group) ? number : request.Group!;
        var phoneKey = string.IsNullOrWhiteSpace(request.PassengerPhone) ? null : request.PassengerPhone!.Trim();
        if (string.IsNullOrWhiteSpace(request.Group) && phoneKey is not null)
        {
            var existingGroup = await _db.Tickets.AsNoTracking()
                .Where(t => t.TripId == trip.Id && t.Status == TicketStatus.Issued
                            && t.PassengerPhone == phoneKey && t.PassengerName == passenger)
                .OrderBy(t => t.Id)
                .Select(t => t.Group)
                .FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(existingGroup)) groupKey = existingGroup!;
        }
        var ticket = new Ticket
        {
            TicketNumber = number,
            TripId = trip.Id,
            SeatNumber = request.SeatNumber,
            PassengerName = passenger,
            PassengerPhone = string.IsNullOrWhiteSpace(request.PassengerPhone) ? null : request.PassengerPhone!.Trim(),
            Price = unitPrice,
            Discount = discount,
            CouponCode = couponCode,
            CouponDiscount = couponDiscount,
            DiscountApprovalId = approvedId,
            DiscountApprovedBy = approvedByName,
            DiscountReason = discReason,
            PaidAmount = paid,
            PaidCash = paidCash,
            PaidWallet = paidWallet,
            PaidInsta = paidInsta,
            PaidSub = paidSub,
            Status = TicketStatus.Issued,
            IssuedAtUtc = now,
            IssuedByUserId = actor.UserId,
            OfficeId = ticketOfficeId,
            Group = groupKey,
            BoardStationId = request.BoardStationId is > 0 ? request.BoardStationId : null,
            AlightStationId = request.AlightStationId is > 0 ? request.AlightStationId : null,
            BagCount = request.Bags is > 0 and <= 20 ? request.Bags : 0,
            BagAmount = bagAmount,
            WalletLast4 = NormalizeLast4(request.WalletLast4),
            IsFemale = request.IsFemale,
            PayMethod = payMethod,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note!.Trim(),
            IsFree = request.IsFree,
            BoardingTime = Fmt.NormalizeTime(request.BoardingTime),
            AgentId = request.AgentId is > 0 ? request.AgentId : null
        };
        _db.Tickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        // استهلاك موافقة الخصم مرة واحدة وربطها بالتذكرة.
        if (approvedId is int usedApproval)
            await new DiscountApprovalService(_db, _audit, _clock).MarkUsedAsync(usedApproval, ticket.Id, ct);

        _db.SeatAllocations.Add(new SeatAllocation
        {
            TripId = trip.Id,
            SeatNumber = ticket.SeatNumber,
            TicketId = ticket.Id,
            CreatedAtUtc = now,
            FromStationId = ticket.BoardStationId,
            ToStationId = ticket.AlightStationId
        });

        // أمر المالك ٢٥ ديسمبر (251947024): لا اختيار خزنة عند البيع — الخزنة تُحدَّد آليًا:
        // خزنة مكتب محطة الصعود، وإن لم يكن للمحطة مكتب فخزنة مكتب الرحلة. أي CashBoxId يصل من الواجهة يُهمَل.
        int cashOfficeId = delegation?.ToOfficeId ?? boardOfficeId ?? trip.OfficeId;
        int? saleBoxId = null;
        int? saleBoxOffice = null;
        {
            var activeBoxes = await _db.CashBoxes.AsNoTracking().Where(b => b.IsActive).ToListAsync(ct);
            var lines = activeBoxes
                .Select(b => new CashBoxService.CashBoxLine(b, 0m, 0m, 0m))
                .ToList();
            saleBoxId = CashBoxService.BoxForOffice(lines, cashOfficeId);
            saleBoxOffice = saleBoxId is null ? null : cashOfficeId;
        }

        // كل جزء يُقيَّد في خزينة المكتب بحركة مستقلة باسم طريقته: نقدي، محفظة، إنستاباي، اشتراك.
        void RevenueRow(decimal amount, string label, string method)
        {
            if (amount <= 0) return;
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = LedgerDirection.In,
                Amount = decimal.Round(amount, 2),
                Method = method,
                Category = "بيع تذكرة",
                Description = $"تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber} - {trip.LineName} - {label}",
                TripId = trip.Id,
                TicketId = ticket.Id,
                UserId = actor.UserId,
                ReferenceNumber = ticket.TicketNumber,
                OfficeId = cashOfficeId,
                CashBoxId = saleBoxId
            });
        }
        if (!request.IsFree)
        {
            RevenueRow(paidCash, "نقدي", "cash");
            RevenueRow(paidWallet, "محفظة إلكترونية", "wallet");
            RevenueRow(paidInsta, "إنستاباي", "insta");
            RevenueRow(paidSub, "اشتراك", "sub");
        }

        _audit.Log(actor, request.IsFree ? "تذكرة مجانية" : "حجز تذكرة", "Ticket", ticket.Id.ToString(),
            (request.IsFree
                ? $"تذكرة مجانية {ticket.TicketNumber} - رحلة {trip.Code} ({trip.LineName}) - كرسي {ticket.SeatNumber} - {passenger} - أصدرها {actor.UserName} - {Fmt.DateTime12(now)}"
                : $"تذكرة {ticket.TicketNumber} - رحلة {trip.Code} - كرسي {ticket.SeatNumber} - {passenger} - {Fmt.Money(ticket.Price)}")
            + (ticket.DueAmount > 0 ? $" - مدفوع {Fmt.Money(paid)} - متبقٍ {Fmt.Money(ticket.DueAmount)}" : "")
            + (ticket.Discount > 0 ? $" - خصم {Fmt.Money(ticket.Discount)} بسبب: {ticket.DiscountReason}" : ""));

        // إشعار المكتب صاحب الخزنة المختارة: «تم اختيار خزنتك في بيع تذكرة» — ولا إشعار إن كانت خزنة مكتب البائع.
        if (!request.IsFree && paid > 0 && saleBoxOffice is int boxOffice && boxOffice != trip.OfficeId)
        {
            var sellingOffice = await _db.Offices.AsNoTracking().Where(o => o.Id == trip.OfficeId).Select(o => o.Name).FirstOrDefaultAsync(ct);
            var boxName = await _db.CashBoxes.AsNoTracking().Where(b => b.Id == saleBoxId).Select(b => b.Name).FirstOrDefaultAsync(ct);
            var recipients = await _db.Users.AsNoTracking()
                .Where(u => u.IsActive && u.OfficeId == boxOffice)
                .Select(u => u.Id).ToListAsync(ct);
            var notifier = new UserNotificationService(_db, _clock);
            foreach (var uid in recipients)
            {
                await notifier.AddAsync(uid, "cashbox",
                    "تم اختيار خزنتك في بيع تذكرة",
                    $"تذكرة {ticket.TicketNumber} بمبلغ {Fmt.Money(paid)} — الخزنة: {boxName ?? "خزنة المكتب"} — "
                    + $"مكتب البيع: {sellingOffice ?? "—"} — الرحلة: {trip.LineName} ({Fmt.DateTime12(trip.DepartureAtUtc)}) — "
                    + $"الراكب: {passenger} — كرسي {ticket.SeatNumber} — {Fmt.DateTime12(now)}",
                    "Ticket", ticket.Id.ToString(), ct);
            }
        }

        await _db.SaveChangesAsync(ct);
        if (fromWallet > 0 && walletSvc is not null)
        {
            var pay = await walletSvc.PayAsync(actor, ticket.PassengerPhone ?? string.Empty, fromWallet, ticket.Id,
                $"دفع تذكرة {ticket.TicketNumber}", ct);
            if (!pay.Succeeded)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<Ticket>.Fail(pay.Error ?? "تعذّر الخصم من المحفظة.", pay.Code ?? "wallet_pay_failed");
            }
        }
        // نقاط الراكب (قرار المالك ٢٥ ديسمبر): نقطة لكل تذكرة مدفوعة، بسطر تدقيق.
        await new LoyaltyService(_db, _clock, _audit).EarnForTicketAsync(ticket, actor, ct);
        await tx.CommitAsync(ct);
        // تلميح فوري: الشاشات المفتوحة تُقفل المقعد في نفس اللحظة بلا انتظار استقصاء.
        LiveHint.Send($"trip:{ticket.TripId}:seat:{ticket.SeatNumber}");
        return OperationResult<Ticket>.Ok(ticket);
    }

    /// <summary>سداد متبقٍ على تذكرة: يدخل الخزينة بحركة «داخل» بنفس رقم التذكرة، ويُحدَّث المدفوع.</summary>
    public async Task<OperationResult<Ticket>> SettleAsync(Actor actor, int ticketId, decimal amount, string? method = null, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<Ticket>.Fail("سداد المتبقي من صلاحية الحجز أو أعلى.", "forbidden");
        if (amount <= 0) return OperationResult<Ticket>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");

        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<Ticket>.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status != TicketStatus.Issued) return OperationResult<Ticket>.Fail("التذكرة ملغاة.", "cancelled");
        if (!actor.CanAccessOffice(ticket.OfficeId)) return OperationResult<Ticket>.Fail("هذه التذكرة تخص مكتبًا آخر.", "forbidden_office");

        var due = ticket.DueAmount;
        if (due <= 0) return OperationResult<Ticket>.Fail("لا يوجد متبقٍ على هذه التذكرة.", "nothing_due");
        var value = decimal.Round(amount, 2);
        if (value > due) return OperationResult<Ticket>.Fail($"المتبقي {Fmt.Money(due)} فقط.", "overpaid");

        var now = _clock.UtcNow;
        ticket.PaidAmount = decimal.Round(ticket.PaidAmount + value, 2);
        // أمر المالك ١ يناير: طريقة الدفع تُسجَّل على التذكرة وفي الخزينة (محفظة/إنستاباي/تحويل) لا تُترك مجهولة.
        var category = "سداد متبقٍ";
        switch (method)
        {
            case "wallet": ticket.PaidWallet = decimal.Round(ticket.PaidWallet + value, 2); category = "سداد محفظة"; break;
            case "instapay": ticket.PaidInsta = decimal.Round(ticket.PaidInsta + value, 2); category = "سداد إنستاباي"; break;
            case "transfer": ticket.PaidCash = decimal.Round(ticket.PaidCash + value, 2); category = "سداد تحويل"; break;
        }
        _db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = LedgerDirection.In,
            Amount = value,
            Category = category,
            Description = $"سداد متبقٍ — تذكرة {ticket.TicketNumber} — كرسي {ticket.SeatNumber}" + (method is null ? "" : $" — {PaymentLinkService.MethodAr(method)}"),
            TripId = ticket.TripId,
            TicketId = ticket.Id,
            UserId = actor.UserId,
            ReferenceNumber = ticket.TicketNumber,
            OfficeId = ticket.OfficeId
        });
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "سداد متبقٍ", "Ticket", ticket.Id.ToString(),
            $"تذكرة {ticket.TicketNumber} — {Fmt.Money(value)} — {(method is null ? "طريقة غير محددة" : PaymentLinkService.MethodAr(method))} — المتبقي بعد السداد {Fmt.Money(ticket.DueAmount)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Ticket>.Ok(ticket);
    }

    /// <summary>
    /// نسبة خصم العميل من فئته أو من قائمة أسعاره (البند ٣٣). صفر إذا لم يكن له فئة ولا قائمة.
    /// تُطابق بالهاتف لأن شبّاك البيع يعرف الهاتف لا المعرّف.
    /// </summary>
    public async Task<decimal> CustomerDiscountPercentAsync(string? phone, CancellationToken ct = default)
    {
        var ph = (phone ?? string.Empty).Trim();
        if (ph.Length < 6) return 0m;
        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Phone == ph, ct);
        if (customer is null) return 0m;

        // قائمة أسعار باسم العميل أولًا، ثم قائمة فئته.
        var lists = await _db.PriceLists.AsNoTracking().Where(p => p.IsActive).ToListAsync(ct);
        var mine = lists.FirstOrDefault(p => p.CustomerId == customer.Id)
                   ?? (customer.CategoryId is int catId ? lists.FirstOrDefault(p => p.CustomerCategoryId == catId) : null);
        if (mine is not null && mine.DiscountPercent > 0) return mine.DiscountPercent;

        if (customer.CategoryId is int cid)
        {
            var category = await _db.CustomerCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct);
            if (category is not null && category.DiscountPercent > 0) return category.DiscountPercent;
        }
        return 0m;
    }

    public async Task<OperationResult> CancelTicketAsync(int ticketId, string? reason, Actor actor, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CancelTicket))
            return OperationResult.Fail("ليس لديك صلاحية إلغاء التذاكر.", "forbidden");

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                var done = await CancelOnceAsync(ticketId, reason, actor, ct);
                if (done.Succeeded && _alerts is not null)
                {
                    try
                    {
                        await _alerts.RaiseAsync("cancel", "إلغاء تذكرة",
                            $"التذكرة #{ticketId} أُلغيت — السبب: {(string.IsNullOrWhiteSpace(reason) ? "غير مكتوب" : reason)} — بواسطة {actor.UserName}.",
                            actor, "Ticket", ticketId.ToString(), ct);
                    }
                    catch { }
                }
                return done;
            }
            catch (Exception ex) when (DbErrors.IsTransientLock(ex) && attempt < MaxAttempts)
            {
                _db.ChangeTracker.Clear();
                await Task.Delay(20 * attempt + Random.Shared.Next(0, 40), ct);
            }
        }
        return OperationResult.Fail("الخدمة مشغولة الآن، أعد المحاولة بعد لحظات.", "busy");
    }

    private async Task<OperationResult> CancelOnceAsync(int ticketId, string? reason, Actor actor, CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(ticket.OfficeId))
            return OperationResult.Fail("هذه التذكرة تخص مكتبًا آخر.", "forbidden");
        if (ticket.Status == TicketStatus.Cancelled)
            return OperationResult.Fail("هذه التذكرة ملغاة بالفعل.", "already_cancelled");
        // يوم مقفول: لا إلغاء على مستندات يوم مقفول إلا بفتح مسجَّل (الفكرة ٤).
        if (_dayLocks is not null && await _dayLocks.IsLockedAsync(ticket.IssuedAtUtc, ct))
            return OperationResult.Fail("يوم هذه التذكرة مقفول بعد التقفيل — لا إلغاء إلا بفتح مسجَّل باسم المالك.", "day_locked");

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        if (trip is not null && trip.Status == TripStatus.Completed)
            return OperationResult.Fail("لا يمكن إلغاء تذكرة رحلة مكتملة.", "trip_completed");

        var now = _clock.UtcNow;
        // قفل سير العمل (أمر المالك ٢٩ ديسمبر): الانتقال يمرّ من مسار واحد مسجَّل.
        var fromStatus = ticket.Status;
        var wf = TicketWorkflow.Transition(ticket, TicketStatus.Cancelled, actor, now, reason);
        if (!wf.Succeeded) return OperationResult.Fail(wf.Error!, wf.Code!);
        _audit.Log(actor, "حالة التذكرة", "Ticket", ticket.Id.ToString(),
            TicketWorkflow.AuditLine(ticket, fromStatus, TicketStatus.Cancelled, actor, now, reason));
        // نقاط الراكب: التذكرة الملغاة تُعكس نقاطها (قرار المالك ٢٥ ديسمبر).
        await new LoyaltyService(_db, _clock, _audit).ReverseForTicketAsync(ticket, actor, ct);

        var allocation = await _db.SeatAllocations.FirstOrDefaultAsync(a => a.TicketId == ticket.Id, ct);
        if (allocation is not null) _db.SeatAllocations.Remove(allocation);

        // البند ٢٢ (طلب المالك ٢٦ ديسمبر): المقعد الذي يُتحرَّر يُعرض تلقائيًا على أول واحد في قائمة الانتظار.
        var firstWaiting = await _db.SeatWaitlists
            .Where(w => w.TripId == ticket.TripId && w.Status == SeatWaitlistService.Waiting)
            .OrderBy(w => w.CreatedAtUtc).ThenBy(w => w.Id)
            .FirstOrDefaultAsync(ct);
        if (firstWaiting is not null)
        {
            firstWaiting.Status = SeatWaitlistService.Offered;
            firstWaiting.OfferedSeat = ticket.SeatNumber;
            firstWaiting.OfferedAtUtc = now;
            _audit.Log(actor, "عرض مقعد من قائمة الانتظار", "SeatWaitlist", firstWaiting.Id.ToString(),
                $"{firstWaiting.PassengerName} — المقعد {ticket.SeatNumber} عُرض تلقائيًا بعد إلغاء التذكرة {ticket.TicketNumber}");
        }

        // إسقاط المتبقي غير المدفوع: التذكرة الآجلة تركت ذمة على 1100، وإلغاؤها يُسقطها بمصروف
        // (مدين 5070 / دائن 1100) بلا حركة نقدية — لا يبقى على الراكب دين على تذكرة ملغاة.
        var unpaid = decimal.Round(ticket.DueAmount, 2);
        if (unpaid > 0.004m)
        {
            var writeOff = new JournalEntry
            {
                EntryDate = Fmt.ToCairo(now).ToString("yyyy-MM-dd"),
                CreatedAtUtc = now,
                Memo = $"إلغاء تذكرة {ticket.TicketNumber} — إسقاط متبقٍ غير مدفوع {Fmt.Money(unpaid)}",
                SourceType = "ticketwriteoff",
                SourceId = ticket.Id.ToString(),
                OfficeId = ticket.OfficeId,
                CreatedBy = actor.UserName,
                Reference = $"JE-WO-{ticket.TicketNumber}"
            };
            writeOff.Lines.Add(new JournalLine { AccountCode = "5070", Debit = unpaid, Credit = 0m, Memo = "إسقاط متبقٍ" });
            writeOff.Lines.Add(new JournalLine { AccountCode = "1100", Debit = 0m, Credit = unpaid, Memo = "إسقاط متبقٍ" });
            _db.JournalEntries.Add(writeOff);
        }

        // رسوم الإلغاء (طلب المالك ٢٤ ديسمبر): نسبة حسب الشريحة الزمنية قبل الانطلاق.
        // بلا شرائح مضبوطة = صفر رسم، فيبقى السلوك كما هو.
        var feePercent = 0;
        try
        {
            var policy = new RefundPolicyService(new SettingsService(_db), _db);
            feePercent = await policy.FeePercentForTicketAsync(ticket.Id, now, ct);
        }
        catch { feePercent = 0; }
        var refundFactor = feePercent <= 0 ? 1m : (100m - feePercent) / 100m;

        // مكتب الرد = **مكتب التحصيل** لا مكتب الرحلة (عيب مُصلح بأمر المالك ٢٤ ديسمبر):
        // كان الرد يُقيَّد على خزينة مكتب الرحلة، فتسالب خزينة المكتب الذي ردّ عن راكب دفع في مكتب آخر.
        // الترتيب: مكتب حركة قبض التذكرة، وإلا مكتب التذكرة نفسه.
        var collectOfficeId = await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Direction == LedgerDirection.In && m.OfficeId != null)
            .OrderBy(m => m.Id).Select(m => m.OfficeId).FirstOrDefaultAsync(ct)
            ?? ticket.OfficeId;

        // الرد يُعكس بنفس تقسيم القبض: جزء لكل طريقة دفع، فتُعكس كل حركة بقيمتها.
        var refundCash = ticket.PaidCash;
        var refundWallet = ticket.PaidWallet;
        var refundInsta = ticket.PaidInsta;
        var refundSub = ticket.PaidSub;

        // قاعدة مقفولة (عطب ٢٦ ديسمبر): الرد = **كل ما دُفع فعلًا** على التذكرة، لا الدفعة الأولى.
        // تذكرة بدفعتين (٤٠ بيعًا ثم ٦٠ سدادًا) كان يُردّ منها ٤٠ فقط وتبقى الـ٦٠ في الخزينة.
        // الجمع في الذاكرة: SQLite لا يجمع decimal على الخادم (وSQL Server يجمعها) — نوحّد السلوك.
        var receivedOnTicket = (await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Direction == LedgerDirection.In)
            .Select(m => m.Amount).ToListAsync(ct)).Sum();
        var refundTarget = decimal.Round(Math.Max(receivedOnTicket, ticket.PaidAmount), 2);
        var splitTotal = decimal.Round(refundCash + refundWallet + refundInsta + refundSub, 2);
        if (refundTarget > splitTotal)
            refundCash = decimal.Round(refundCash + (refundTarget - splitTotal), 2); // الفرق يُرد نقدًا
        if (refundTarget <= 0 && splitTotal == 0)
            refundCash = decimal.Round(ticket.PaidAmount, 2); // تذاكر قديمة قبل فصل الخانات
        void RefundRow(decimal amount, string label, string method)
        {
            amount = decimal.Round(amount * refundFactor, 2); // بعد خصم رسم الإلغاء إن وُجد
            if (amount <= 0) return;
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = LedgerDirection.Out,
                Amount = decimal.Round(amount, 2),
                Method = method,
                Category = "إلغاء تذكرة",
                Description = $"رد قيمة تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber}" + label,
                TripId = ticket.TripId,
                TicketId = ticket.Id,
                UserId = actor.UserId,
                ReferenceNumber = ticket.TicketNumber,
                OfficeId = collectOfficeId
            });
        }
        RefundRow(refundCash, " - نقدي", "cash");
        RefundRow(refundWallet, " - محفظة إلكترونية", "wallet");
        RefundRow(refundInsta, " - إنستاباي", "insta");
        RefundRow(refundSub, " - اشتراك", "sub");

        if (feePercent > 0)
        {
            _audit.Log(actor, "رسم إلغاء", "Ticket", ticket.Id.ToString(),
                $"تذكرة {ticket.TicketNumber} — رسم {feePercent}% — المدفوع {Fmt.Money(ticket.PaidAmount)} — المردود بعد الرسم {Fmt.Money(decimal.Round(ticket.PaidAmount * refundFactor, 2))}");
        }

        _audit.Log(actor, "إلغاء تذكرة", "Ticket", ticket.Id.ToString(),
            $"إلغاء تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber} - {ticket.PassengerName} - {Fmt.Money(ticket.Price)} - المدفوع {Fmt.Money(ticket.PaidAmount)}" +
            (string.IsNullOrWhiteSpace(reason) ? "" : $" - السبب: {reason!.Trim()}"));

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// «لم يحضر» (طلب المالك ٢٤ ديسمبر): تُسجَّل بعد انطلاق الحافلة فقط، وتُطبَّق سياسة عدم الحضور
    /// (لا يُرد شيء / النصف / كامل المبلغ). لا تُحرَّر المقاعد ولا تُلغى التذكرة — الرحلة انطلقت
    /// والإيراد يبقى، والردّ (إن وُجد) يُقيَّد على مكتب التحصيل مثل الإلغاء، ويُسقَط المتبقي غير المدفوع.
    /// </summary>
    public async Task<OperationResult<NoShowResult>> MarkNoShowAsync(int ticketId, Actor actor, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CancelTicket))
            return OperationResult<NoShowResult>.Fail("ليس لديك صلاحية تسجيل عدم الحضور.", "forbidden");
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<NoShowResult>.Fail("التذكرة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(ticket.OfficeId))
            return OperationResult<NoShowResult>.Fail("هذه التذكرة تخص مكتبًا آخر.", "forbidden");
        if (ticket.Status == TicketStatus.Cancelled)
            return OperationResult<NoShowResult>.Fail("التذكرة ملغاة — لا يُسجَّل عدم حضور.", "cancelled");
        if (ticket.Status == TicketStatus.NoShow)
            return OperationResult<NoShowResult>.Fail("سُجّل عدم الحضور لهذه التذكرة بالفعل.", "already_noshow");
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        if (trip is null) return OperationResult<NoShowResult>.Fail("الرحلة غير موجودة.", "no_trip");
        var now = _clock.UtcNow;
        if (trip.DepartureAtUtc > now)
            return OperationResult<NoShowResult>.Fail("لا يُسجَّل عدم الحضور قبل انطلاق الرحلة.", "not_departed");
        if (trip.Status == TripStatus.Cancelled)
            return OperationResult<NoShowResult>.Fail("الرحلة ملغاة — استخدم إلغاء التذكرة.", "trip_cancelled");

        var policy = await new RefundPolicyService(new SettingsService(_db), _db).LoadAsync(ct);
        var factor = !policy.NoShowEnabled ? 0m : policy.NoShow switch { "half" => 0.5m, "refund" => 1m, _ => 0m };

        var collectOfficeId = await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Direction == LedgerDirection.In && m.OfficeId != null)
            .OrderBy(m => m.Id).Select(m => m.OfficeId).FirstOrDefaultAsync(ct)
            ?? ticket.OfficeId;

        var fromNoShow = ticket.Status;
        var wfNoShow = TicketWorkflow.Transition(ticket, TicketStatus.NoShow, actor, now, "انطلقت الحافلة ولم يستقلّ");
        if (!wfNoShow.Succeeded) return OperationResult<NoShowResult>.Fail(wfNoShow.Error!, wfNoShow.Code!);
        _audit.Log(actor, "حالة التذكرة", "Ticket", ticket.Id.ToString(),
            TicketWorkflow.AuditLine(ticket, fromNoShow, TicketStatus.NoShow, actor, now, "انطلقت الحافلة ولم يستقلّ"));

        // تفكيك المقعد (أمر المالك ٣٠ ديسمبر): من لم يحضر يُفرَّغ مقعده من تخصيص الرحلة،
        // فتصح خريطة المقاعد وعدّ الإشغال، ويمكن بيع المقعد لجزء آخر. التذكرة تبقى بأثرها ولا تُحذف.
        var noShowAlloc = await _db.SeatAllocations.FirstOrDefaultAsync(a => a.TicketId == ticket.Id, ct);
        if (noShowAlloc is not null)
        {
            _db.SeatAllocations.Remove(noShowAlloc);
            _audit.Log(actor, "تفكيك مقعد", "Ticket", ticket.Id.ToString(),
                $"تذكرة {ticket.TicketNumber} — فُكّ المقعد {ticket.SeatNumber} بعد تسجيل عدم الحضور");
        }

        var unpaid = decimal.Round(ticket.DueAmount, 2);
        if (unpaid > 0.004m)
        {
            var writeOff = new JournalEntry
            {
                EntryDate = Fmt.ToCairo(now).ToString("yyyy-MM-dd"),
                CreatedAtUtc = now,
                Memo = $"عدم حضور تذكرة {ticket.TicketNumber} — إسقاط متبقٍ غير مدفوع {Fmt.Money(unpaid)}",
                SourceType = "ticketwriteoff",
                SourceId = ticket.Id.ToString(),
                OfficeId = ticket.OfficeId,
                CreatedBy = actor.UserName,
                Reference = $"JE-NS-{ticket.TicketNumber}"
            };
            writeOff.Lines.Add(new JournalLine { AccountCode = "5070", Debit = unpaid, Credit = 0m, Memo = "إسقاط متبقٍ" });
            writeOff.Lines.Add(new JournalLine { AccountCode = "1100", Debit = 0m, Credit = unpaid, Memo = "إسقاط متبقٍ" });
            _db.JournalEntries.Add(writeOff);
        }

        var refunded = 0m;
        void RefundRow(decimal amount, string label, string method)
        {
            amount = decimal.Round(amount * factor, 2);
            if (amount <= 0) return;
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = LedgerDirection.Out,
                Amount = amount,
                Method = method,
                Category = "عدم حضور",
                Description = $"عدم حضور تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber}" + label,
                TripId = ticket.TripId,
                TicketId = ticket.Id,
                UserId = actor.UserId,
                ReferenceNumber = ticket.TicketNumber,
                OfficeId = collectOfficeId
            });
            refunded += amount;
        }
        if (factor > 0)
        {
            var any = ticket.PaidCash + ticket.PaidWallet + ticket.PaidInsta + ticket.PaidSub;
            if (any == 0 && ticket.PaidAmount > 0)
                RefundRow(ticket.PaidAmount, " - نقدي", "cash");
            else
            {
                RefundRow(ticket.PaidCash, " - نقدي", "cash");
                RefundRow(ticket.PaidWallet, " - محفظة إلكترونية", "wallet");
                RefundRow(ticket.PaidInsta, " - إنستاباي", "insta");
                RefundRow(ticket.PaidSub, " - اشتراك", "sub");
            }
        }

        _audit.Log(actor, "لم يحضر", "Ticket", ticket.Id.ToString(),
            $"تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber} - {ticket.PassengerName} - " +
            $"السياسة: {(policy.NoShowEnabled ? RefundPolicyService.NoShowName(policy.NoShow) : "غير مفعّلة — لا يُرد شيء")} - المدفوع {Fmt.Money(ticket.PaidAmount)} - المردود {Fmt.Money(refunded)}");

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OperationResult<NoShowResult>.Ok(new NoShowResult(ticket.TicketNumber, ticket.SeatNumber, policy.NoShow, refunded, unpaid));
    }

    public sealed record NoShowResult(string TicketNumber, int Seat, string Policy, decimal Refunded, decimal WrittenOff);

    /// <summary>نتيجة إلغاء حجز كامل: كم تذكرة، أي مقاعد، وكم استُرد.</summary>
    public sealed record BookingCancelResult(int Tickets, string Seats, decimal Refund, decimal Fee = 0m, IReadOnlyList<int>? FeePercents = null);

    /// <summary>
    /// إلغاء الحجز كله: زر الإلغاء على أي تذكرة يُلغي كل مقاعد الحجز معًا (طلب المالك)،
    /// ويعيد كل الكراسي إلى المتاح ويسترد كل المدفوع (نقدي ومحفظة وإنستاباي واشتراك).
    /// </summary>
    public async Task<OperationResult<BookingCancelResult>> CancelBookingAsync(int ticketId, string? reason, Actor actor, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CancelTicket))
            return OperationResult<BookingCancelResult>.Fail("ليس لديك صلاحية إلغاء التذاكر.", "forbidden");
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<BookingCancelResult>.Fail("التذكرة غير موجودة.", "not_found");
        var key = ticket.Group ?? ticket.TicketNumber;
        var group = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == key && t.Status == TicketStatus.Issued)
            .OrderBy(t => t.SeatNumber).ToListAsync(ct);
        if (group.Count == 0) return OperationResult<BookingCancelResult>.Fail("هذه التذكرة ملغاة بالفعل.", "already_cancelled");

        var seats = new List<int>();
        var refund = 0m;
        var fees = 0m;
        var feePercents = new List<int>();
        var policy = new RefundPolicyService(new SettingsService(_db), _db);
        foreach (var one in group)
        {
            // رسم الإلغاء حسب شريحة الوقت قبل الانطلاق — يُحسب قبل الإلغاء لأن الحالة تتغير بعده.
            var feePercent = 0;
            try { feePercent = await policy.FeePercentForTicketAsync(one.Id, _clock.UtcNow, ct); } catch { feePercent = 0; }
            var r = await CancelTicketAsync(one.Id, reason, actor, ct);
            if (!r.Succeeded) return OperationResult<BookingCancelResult>.Fail($"تعذّر إلغاء التذكرة {one.TicketNumber}: {r.Error}", r.Code);
            seats.Add(one.SeatNumber);
            var net = decimal.Round(one.PaidAmount * (100m - feePercent) / 100m, 2);
            refund += net;
            fees += one.PaidAmount - net;
            if (feePercent > 0) feePercents.Add(feePercent);
        }
        seats.Sort();
        var label = string.Join("، ", seats);
        _audit.Log(actor, "إلغاء حجز كامل", "Ticket", ticketId.ToString(),
            $"أُلغي حجز {group.Count} تذكرة (المقاعد {label}) ورُدّ {Fmt.Money(refund)}" +
            (fees > 0 ? $" بعد رسم إلغاء {string.Join("/", feePercents.Distinct())}% قدره {Fmt.Money(fees)}" : "") +
            (string.IsNullOrWhiteSpace(reason) ? "" : $" - السبب: {reason!.Trim()}"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<BookingCancelResult>.Ok(new BookingCancelResult(group.Count, label, refund, fees, feePercents.Distinct().ToList()));
    }

    public async Task<IReadOnlyList<Ticket>> TripTicketsAsync(int tripId, CancellationToken ct = default)
        => await _db.Tickets.AsNoTracking().Where(t => t.TripId == tripId).OrderBy(t => t.SeatNumber).ToListAsync(ct);

    public async Task<Ticket?> FindTicketAsync(int ticketId, CancellationToken ct = default)
        => await _db.Tickets.AsNoTracking().Include(t => t.Trip).FirstOrDefaultAsync(t => t.Id == ticketId, ct);

    /// <summary>سطر تذكرة داخل الحجز: تُعرض كلها في شاشة التعديل ليختار المالك واحدة يعدّلها.</summary>
    public sealed record GroupTicketRow(int Id, int SeatNumber, string PassengerName, bool Issued, decimal Paid);

    public sealed record TicketRow(Ticket Ticket, string TripCode, string LineName, string OfficeName,
        DateTime TripDepartureAtUtc = default, DateTime TicketIssuedAtUtc = default);

    /// <summary>مؤشرات شاشة الكراسي والتذاكر: بيع اليوم، محصّل اليوم، متبقٍ على الركاب، ملغاة.</summary>
    public sealed record TicketIndicators(int SoldToday, decimal CollectedToday, decimal Due, int Cancelled);

    public async Task<TicketIndicators> IndicatorsAsync(string? group, DateTime todayCairoUtcStart, DateTime todayCairoUtcEnd, CancellationToken ct = default)
    {
        var rows = from ticket in _db.Tickets.AsNoTracking()
                   join trip in _db.Trips.AsNoTracking() on ticket.TripId equals trip.Id
                   join office in _db.Offices.AsNoTracking() on trip.OfficeId equals office.Id
                   select new { Ticket = ticket, OfficeGroup = office.Group };
        if (!string.IsNullOrWhiteSpace(group)) rows = rows.Where(x => x.OfficeGroup == group);
        var list = await rows.Select(x => new { x.Ticket.Status, x.Ticket.Price, x.Ticket.PaidAmount, x.Ticket.IssuedAtUtc }).ToListAsync(ct);
        var active = list.Where(x => x.Status != TicketStatus.Cancelled).ToList();
        var today = active.Where(x => x.IssuedAtUtc >= todayCairoUtcStart && x.IssuedAtUtc < todayCairoUtcEnd).ToList();
        return new TicketIndicators(
            today.Count,
            today.Sum(x => x.PaidAmount),
            active.Sum(x => Math.Max(0m, x.Price - x.PaidAmount)),
            list.Count(x => x.Status == TicketStatus.Cancelled));
    }

    /// <summary>بحث نصّي في التذاكر: رقم التذكرة أو اسم الراكب أو الهاتف أو كود الرحلة.</summary>
    public async Task<IReadOnlyList<TicketRow>> FindTicketsAsync(string? text, int? officeId, int limit = 50, CancellationToken ct = default, string? group = null)
    {
        var q = (text ?? string.Empty).Trim();
        var rows = from ticket in _db.Tickets.AsNoTracking()
                   join trip in _db.Trips.AsNoTracking() on ticket.TripId equals trip.Id
                   join office in _db.Offices.AsNoTracking() on trip.OfficeId equals office.Id
                   select new { Ticket = ticket, TripCode = trip.Code, trip.LineName, OfficeName = office.Name, OfficeGroup = office.Group, TripDate = trip.DepartureAtUtc };

        if (officeId is not null) rows = rows.Where(x => x.Ticket.OfficeId == officeId);
        if (!string.IsNullOrWhiteSpace(group))
            // لا تُسقط الرحلات التي لا مجموعة لمكتبها: تظهر في تبويب المجموعة المفتوح (وتبقى في «الكل»).
            rows = rows.Where(x => x.OfficeGroup == group || string.IsNullOrEmpty(x.OfficeGroup));
        if (q.Length > 0)
            rows = rows.Where(x => x.Ticket.TicketNumber.Contains(q)
                                   || x.Ticket.PassengerName.Contains(q)
                                   || (x.Ticket.PassengerPhone != null && x.Ticket.PassengerPhone.Contains(q))
                                   || x.TripCode.Contains(q));

        return await rows.OrderByDescending(x => x.Ticket.Id).Take(limit)
            .Select(x => new TicketRow(x.Ticket, x.TripCode, x.LineName, x.OfficeName, x.TripDate, x.Ticket.IssuedAtUtc))
            .ToListAsync(ct);
    }

    /// <summary>تعديل بيانات الراكب في تذكرة سارية (الاسم والهاتف) مع تسجيل في سجل التدقيق.</summary>
    public async Task<OperationResult> UpdatePassengerAsync(int ticketId, string? name, string? phone, Actor actor, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status == TicketStatus.Cancelled)
            return OperationResult.Fail("لا يمكن تعديل تذكرة ملغاة.", "cancelled");

        var newName = (name ?? string.Empty).Trim();
        if (newName.Length < 3) return OperationResult.Fail("اسم الراكب مطلوب (٣ أحرف على الأقل).", "invalid_name");
        if (newName.Length > 120) return OperationResult.Fail("اسم الراكب أطول من المسموح (١٢٠ حرفًا) — اختصره.", "name_too_long");

        var old = $"{ticket.PassengerName} / {ticket.PassengerPhone ?? "—"}";
        ticket.PassengerName = newName;
        ticket.PassengerPhone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim();
        _audit.Log(actor, "تعديل بيانات راكب", "Ticket", ticket.Id.ToString(),
            $"تذكرة {ticket.TicketNumber}: {old} ← {ticket.PassengerName} / {ticket.PassengerPhone ?? "—"}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>تعديل بيانات التذكرة كما في القديمة (ticketEdit): الاسم والهاتف والمقعد والمحطات والملاحظة والسعر والمدفوع وطريقة الدفع.</summary>
    public async Task<OperationResult> UpdateTicketAsync(int ticketId, string? name, string? phone, int? seatNumber,
        int? boardStationId, int? alightStationId, string? note, decimal? price, decimal? paid, string? payMethod,
        Actor actor, CancellationToken ct = default,
        decimal? paidCash = null, decimal? paidWallet = null, decimal? paidInsta = null, decimal? paidSub = null,
        string? boardingTime = null, int? bags = null)
    {
        var ticket = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status == TicketStatus.Cancelled)
            return OperationResult.Fail("لا يمكن تعديل تذكرة ملغاة.", "cancelled");

        var newName = (name ?? string.Empty).Trim();
        if (newName.Length < 3) return OperationResult.Fail("اسم الراكب مطلوب (٣ أحرف على الأقل).", "invalid_name");
        if (newName.Length > 120) return OperationResult.Fail("اسم الراكب أطول من المسموح (١٢٠ حرفًا) — اختصره.", "name_too_long");

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == ticket.TripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "trip_not_found");

        // تغيير المقعد: لا بد أن يكون متاحًا في نفس الرحلة.
        if (seatNumber is > 0 && seatNumber != ticket.SeatNumber)
        {
            if (seatNumber > trip.SeatCapacity)
                return OperationResult.Fail($"رقم الكرسي يجب أن يكون بين ١ و {trip.SeatCapacity}.", "seat_out_of_range");
            // الإتاحة على الجزء المطلوب: مقعد مباع لجزء لا يتقاطع مع جزئك ليس مشغولًا عليك.
            var moveFrom = boardStationId is > 0 ? boardStationId : ticket.BoardStationId;
            var moveTo = alightStationId is > 0 ? alightStationId : ticket.AlightStationId;
            var otherAllocs = await _db.SeatAllocations.AsNoTracking()
                .Where(a => a.TripId == trip.Id && a.SeatNumber == seatNumber && a.TicketId != ticket.Id)
                .Select(a => new { a.FromStationId, a.ToStationId }).ToListAsync(ct);
            if (otherAllocs.Count > 0)
            {
                var orders = await StationOrdersAsync(ct);
                if (otherAllocs.Any(a => SegmentSeat.Overlaps(moveFrom, moveTo, a.FromStationId, a.ToStationId, orders)))
                    return OperationResult.Fail(SeatTakenMessage(seatNumber.Value), "seat_taken");
            }
            var alloc = await _db.SeatAllocations.FirstOrDefaultAsync(a => a.TripId == trip.Id && a.TicketId == ticket.Id, ct);
            if (alloc is not null) alloc.SeatNumber = seatNumber.Value;
            else _db.SeatAllocations.Add(new SeatAllocation { TripId = trip.Id, SeatNumber = seatNumber.Value, TicketId = ticket.Id, CreatedAtUtc = _clock.UtcNow });
            ticket.SeatNumber = seatNumber.Value;
        }

        var old = $"{ticket.PassengerName} / {ticket.PassengerPhone ?? "—"} / كرسي {ticket.SeatNumber}";
        ticket.PassengerName = newName;
        ticket.PassengerPhone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim();
        if (boardStationId is > 0) ticket.BoardStationId = boardStationId;
        if (alightStationId is > 0) ticket.AlightStationId = alightStationId;
        if (note is not null) ticket.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        // وقت التحرك من المحطة: يُحفظ كما أُدخل، ويمسحه صاحب التذكرة بتركه فارغًا.
        if (boardingTime is not null) ticket.BoardingTime = Fmt.NormalizeTime(boardingTime);
        // عدد الشنط (كتان): ٠ إلى ٥ كما في شاشة البيع.
        if (bags is not null) ticket.BagCount = bags.Value is > 0 and <= 5 ? bags.Value : 0;

        // السعر والمدفوع وطريقة الدفع: للمحاسب والمدير فقط كما في القديمة.
        if (Permissions.Has(actor.Role, Capability.ViewTreasury))
        {
            var oldPrice = ticket.Price;
            if (price is > 0) ticket.Price = decimal.Round(price.Value, 2);
            var priceDelta = decimal.Round(ticket.Price - oldPrice, 2);
            var oldCash = ticket.PaidCash;
            var oldWallet = ticket.PaidWallet;
            var oldInsta = ticket.PaidInsta;
            var oldSub = ticket.PaidSub;
            if (paidCash is not null || paidWallet is not null || paidInsta is not null || paidSub is not null)
            {
                // تذاكر قديمة: المدفوع محفوظ في PaidAmount وحده والخانات أصفار. تُطبَّع هنا فقط عند تعديل
                // المال، حتى لا تُحسب فروق خزينة وهمية. أما تعديل الاسم/الوقت/المقعد فلا يمسّ أي مبلغ إطلاقًا.
                NormalizeLegacyPaid(ticket);
                oldCash = ticket.PaidCash;
                oldWallet = ticket.PaidWallet;
                oldInsta = ticket.PaidInsta;
                oldSub = ticket.PaidSub;
                var cash = decimal.Round(Math.Max(0m, paidCash ?? oldCash), 2);
                var wallet = decimal.Round(Math.Max(0m, paidWallet ?? oldWallet), 2);
                var insta = decimal.Round(Math.Max(0m, paidInsta ?? oldInsta), 2);
                var sub = decimal.Round(Math.Max(0m, paidSub ?? oldSub), 2);
                var newTotal = decimal.Round(cash + wallet + insta + sub, 2);
                if (newTotal > ticket.Price - ticket.Discount)
                    return OperationResult.Fail($"المدفوع أكبر من صافي سعر التذكرة ({Fmt.Money(ticket.Price - ticket.Discount)}).", "overpaid");

                // الخزينة تُصحَّح بالفرق فقط، ولكل طريقة حركتها: زيادة «داخل» أو تخفيض «خارج».
                var diffs = new List<string>();
                void Adjust(decimal diff, string label)
                {
                    if (diff == 0m) return;
                    var up = diff > 0m;
                    _db.TreasuryTransactions.Add(new TreasuryTransaction
                    {
                        OccurredAtUtc = _clock.UtcNow,
                        Direction = up ? LedgerDirection.In : LedgerDirection.Out,
                        Amount = decimal.Round(Math.Abs(diff), 2),
                        Method = label.Contains("محفظة") ? "wallet" : label.Contains("إنستاباي") ? "insta" : label.Contains("اشتراك") ? "sub" : "cash",
                        Category = "تعديل فرق تذكرة",
                        Description = $"تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber} - {label} - {(up ? "زيادة" : "تخفيض")} بالتعديل",
                        TripId = ticket.TripId,
                        TicketId = ticket.Id,
                        UserId = actor.UserId,
                        ReferenceNumber = ticket.TicketNumber,
                        OfficeId = ticket.OfficeId
                    });
                    diffs.Add($"{label} {Fmt.Money(diff)}");
                }
                Adjust(cash - oldCash, "نقدي");
                Adjust(wallet - oldWallet, "محفظة إلكترونية");
                Adjust(insta - oldInsta, "إنستاباي");
                Adjust(sub - oldSub, "اشتراك");

                ticket.PaidCash = cash;
                ticket.PaidWallet = wallet;
                ticket.PaidInsta = insta;
                ticket.PaidSub = sub;
                ticket.PaidAmount = newTotal;
                var used = new List<string>(4);
                if (cash > 0) used.Add("cash");
                if (wallet > 0) used.Add("wallet");
                if (insta > 0) used.Add("insta");
                if (sub > 0) used.Add("sub");
                ticket.PayMethod = used.Count > 1 ? "mixed" : used.Count == 1 ? used[0] : (ticket.PayMethod ?? "cash");

                if (diffs.Count > 0)
                {
                    _audit.Log(actor, "تعديل مدفوع تذكرة", "Ticket", ticket.Id.ToString(),
                        $"تذكرة {ticket.TicketNumber} - كرسي {ticket.SeatNumber} - المدفوع {Fmt.Money(oldCash + oldWallet + oldInsta + oldSub)} ← {Fmt.Money(newTotal)}"
                        + " - الفروق: " + string.Join("، ", diffs));
                }
            }
            // فرق السعر وحده هو ما يغيّر الإيراد: الزيادة ذمة على الراكب تُقيَّد إيرادًا،
            // والنقص يُقيَّد على المردودات. زيادة «المدفوع» لا تدخل هنا إطلاقًا.
            if (priceDelta != 0m)
            {
                var priceEntry = new JournalEntry
                {
                    EntryDate = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
                    CreatedAtUtc = _clock.UtcNow,
                    Memo = $"تعديل سعر تذكرة {ticket.TicketNumber} — كرسي {ticket.SeatNumber} — فرق {Fmt.Money(priceDelta)}",
                    SourceType = "ticketprice",
                    SourceId = ticket.Id.ToString(),
                    OfficeId = ticket.OfficeId,
                    CreatedBy = actor.UserName,
                    Reference = $"JE-PE-{ticket.TicketNumber}",
                    CostCenter = await TreasuryPostingService.CostCenterForTripAsync(_db, ticket.TripId, ct)
                };
                if (priceDelta > 0)
                {
                    priceEntry.Lines.Add(new JournalLine { AccountCode = "1100", Debit = priceDelta, Credit = 0m, Memo = "فرق سعر — ذمة" });
                    priceEntry.Lines.Add(new JournalLine { AccountCode = "4010", Debit = 0m, Credit = priceDelta, Memo = "فرق سعر — إيراد" });
                }
                else
                {
                    priceEntry.Lines.Add(new JournalLine { AccountCode = "5070", Debit = -priceDelta, Credit = 0m, Memo = "فرق سعر — تخفيض" });
                    priceEntry.Lines.Add(new JournalLine { AccountCode = "1100", Debit = 0m, Credit = -priceDelta, Memo = "فرق سعر — تخفيض" });
                }
                _db.JournalEntries.Add(priceEntry);
            }

            else if (paid is not null && paid.Value >= 0 && paid.Value <= ticket.Price - ticket.Discount)
            {
                ticket.PaidAmount = decimal.Round(paid.Value, 2);
                var legacyMethod = (ticket.PayMethod ?? "cash").Trim().ToLowerInvariant();
                ticket.PaidCash = legacyMethod is "wallet" or "insta" or "sub" ? 0 : ticket.PaidAmount;
                ticket.PaidWallet = legacyMethod == "wallet" ? ticket.PaidAmount : 0;
                ticket.PaidInsta = legacyMethod == "insta" ? ticket.PaidAmount : 0;
                ticket.PaidSub = legacyMethod == "sub" ? ticket.PaidAmount : 0;
            }
            if (!string.IsNullOrWhiteSpace(payMethod)) ticket.PayMethod = payMethod;
        }

        _audit.Log(actor, "تعديل بيانات تذكرة", "Ticket", ticket.Id.ToString(),
            $"تذكرة {ticket.TicketNumber}: {old} ← {ticket.PassengerName} / {ticket.PassengerPhone ?? "—"} / كرسي {ticket.SeatNumber}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// تذكرة مدفوعة بالطريقة القديمة (PaidAmount وحده): تُسقَط على الخانة الموافقة لطريقة دفعها.
    /// لا تُلمس تذكرة لها أي مبلغ في الخانات الأربع.
    /// </summary>
    public static void NormalizeLegacyPaid(Ticket ticket)
    {
        if (ticket.PaidCash + ticket.PaidWallet + ticket.PaidInsta + ticket.PaidSub != 0m) return;
        if (ticket.PaidAmount <= 0m) return;
        var legacyMethod = (ticket.PayMethod ?? "cash").Trim().ToLowerInvariant();
        ticket.PaidCash = legacyMethod is "wallet" or "insta" or "sub" ? 0m : ticket.PaidAmount;
        ticket.PaidWallet = legacyMethod == "wallet" ? ticket.PaidAmount : 0m;
        ticket.PaidInsta = legacyMethod == "insta" ? ticket.PaidAmount : 0m;
        ticket.PaidSub = legacyMethod == "sub" ? ticket.PaidAmount : 0m;
    }

    /// <summary>المدفوع الفعلي في خانة معيّنة (يراعي التذاكر القديمة المحفوظة في PaidAmount).</summary>
    public static decimal EffectivePaid(Ticket ticket, string method)
    {
        var sum = ticket.PaidCash + ticket.PaidWallet + ticket.PaidInsta + ticket.PaidSub;
        if (sum == 0m && ticket.PaidAmount > 0m)
        {
            var legacy = (ticket.PayMethod ?? "cash").Trim().ToLowerInvariant();
            return legacy == method ? ticket.PaidAmount : (method == "cash" && legacy is not ("wallet" or "insta" or "sub") ? ticket.PaidAmount : 0m);
        }
        return method switch
        {
            "wallet" => ticket.PaidWallet,
            "insta" => ticket.PaidInsta,
            "sub" => ticket.PaidSub,
            _ => ticket.PaidCash
        };
    }

    /// <summary>
    /// توزيع تغيير في إجمالي طريقة دفع على مقاعد الحجز مع **الحفاظ على توزيع كل مقعد كما هو**:
    /// الزيادة تُضاف على آخر مقعد، والنقص يُخصم من آخر المقاعد تنازليًا. لا يُعاد التوزيع من الصفر.
    /// </summary>
    public static IReadOnlyList<decimal> Redistribute(IReadOnlyList<decimal> current, decimal newTotal)
    {
        var list = current.Select(v => decimal.Round(Math.Max(0m, v), 2)).ToList();
        var delta = decimal.Round(decimal.Round(Math.Max(0m, newTotal), 2) - list.Sum(), 2);
        if (list.Count == 0 || delta == 0m) return list;
        if (delta > 0m)
        {
            list[^1] = decimal.Round(list[^1] + delta, 2);
            return list;
        }
        var need = -delta;
        for (var i = list.Count - 1; i >= 0 && need > 0m; i--)
        {
            var take = Math.Min(list[i], need);
            list[i] = decimal.Round(list[i] - take, 2);
            need = decimal.Round(need - take, 2);
        }
        return list;
    }

    /// <summary>
    /// توزيع مبلغ إجمالي على عدد تذاكر بالتساوي (بفارق cents على آخر تذكرة) — يستخدمه تعديل الحجز
    /// حين تُدخل المبالغ مرة واحدة للحجز كله (طلب المالك ٢٣ ديسمبر).
    /// </summary>
    public static IReadOnlyList<decimal> SplitAcross(decimal total, int count)
    {
        if (count <= 0) return Array.Empty<decimal>();
        total = decimal.Round(Math.Max(0m, total), 2);
        var each = Math.Floor(total / count * 100m) / 100m;
        var list = new List<decimal>(count);
        var used = 0m;
        for (var i = 0; i < count - 1; i++) { list.Add(each); used += each; }
        list.Add(decimal.Round(total - used, 2));
        return list;
    }

    /// <summary>مدخلات صفحة تعديل الحجز بشكل شاشة البيع (بيانات واحدة للحجز كله).</summary>
    public sealed class TicketGroupEditInput
    {
        public string? PassengerName { get; set; }
        public string? PassengerPhone { get; set; }
        public int? BoardStationId { get; set; }
        public int? AlightStationId { get; set; }
        public string? BoardingTime { get; set; }
        public decimal? Price { get; set; }
        public string? Note { get; set; }
        public int? Bags { get; set; }
        public IReadOnlyList<int>? SeatNumbers { get; set; }
        public IReadOnlyList<string>? SeatNames { get; set; }
        public decimal? PaidCash { get; set; }
        public decimal? PaidWallet { get; set; }
        public decimal? PaidInsta { get; set; }
    }

    /// <summary>
    /// يبني سطور الحفظ من مدخلات الصفحة. قاعدة المال: إن لم يتغيّر إجمالي طريقة دفع لا تُرسل مبالغ
    /// لتلك الطريقة إطلاقًا (فتبقى توزيعة كل مقعد كما هي)، وإن تغيّر يُوزَّع الفرق فقط مع الحفاظ على توزيع المقاعد.
    /// </summary>
    public static List<TicketEditRow> BuildGroupRows(IReadOnlyList<Ticket> group, TicketGroupEditInput input)
    {
        var n = group.Count;
        var rows = new List<TicketEditRow>(n);
        if (n == 0) return rows;

        decimal[] current(string method) => group.Select(t => EffectivePaid(t, method)).ToArray();
        var cash = current("cash");
        var wallet = current("wallet");
        var insta = current("insta");

        var newCash = input.PaidCash is not null && decimal.Round(input.PaidCash.Value, 2) != decimal.Round(cash.Sum(), 2)
            ? Redistribute(cash, input.PaidCash.Value) : null;
        var newWallet = input.PaidWallet is not null && decimal.Round(input.PaidWallet.Value, 2) != decimal.Round(wallet.Sum(), 2)
            ? Redistribute(wallet, input.PaidWallet.Value) : null;
        var newInsta = input.PaidInsta is not null && decimal.Round(input.PaidInsta.Value, 2) != decimal.Round(insta.Sum(), 2)
            ? Redistribute(insta, input.PaidInsta.Value) : null;

        for (var i = 0; i < n; i++)
        {
            var t = group[i];
            var name = input.SeatNames is not null && i < input.SeatNames.Count && !string.IsNullOrWhiteSpace(input.SeatNames[i])
                ? input.SeatNames[i]
                : input.PassengerName;
            rows.Add(new TicketEditRow
            {
                TicketId = t.Id,
                PassengerName = name,
                PassengerPhone = input.PassengerPhone,
                SeatNumber = input.SeatNumbers is not null && i < input.SeatNumbers.Count ? input.SeatNumbers[i] : null,
                BoardStationId = input.BoardStationId,
                AlightStationId = input.AlightStationId,
                BoardingTime = input.BoardingTime,
                Price = input.Price,
                PaidCash = newCash?[i],
                PaidWallet = newWallet?[i],
                PaidInsta = newInsta?[i],
                PaidSub = null,
                Note = input.Note,
                Bags = input.Bags
            });
        }
        return rows;
    }

    /// <summary>
    /// تعديل كل مقاعد الحجز في صفحة واحدة: تُطبَّق السطور في معاملة واحدة، فإن فشل سطر واحد
    /// رجع كل شيء كما كان (لا نصف تعديل محفوظ).
    /// </summary>
    public async Task<OperationResult> UpdateGroupAsync(int anchorTicketId, IReadOnlyList<TicketEditRow> rows,
        Actor actor, CancellationToken ct = default)
    {
        var anchor = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == anchorTicketId, ct);
        if (anchor is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (rows is null || rows.Count == 0) return OperationResult.Fail("لا يوجد ما يُحفظ.", "empty");

        var key = anchor.Group ?? anchor.TicketNumber;
        var groupIds = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == key)
            .Select(t => t.Id).ToListAsync(ct);
        if (rows.Any(r => !groupIds.Contains(r.TicketId)))
            return OperationResult.Fail("أحد السطور لا يخص هذا الحجز.", "not_in_group");

        // لا مقعدين لنفس الرقم في الحفظة الواحدة (تبديل المقاعد داخل الحجز يحتاج حفظين).
        var seats = rows.Where(r => r.SeatNumber is > 0).Select(r => r.SeatNumber!.Value).ToList();
        if (seats.Count != seats.Distinct().Count())
            return OperationResult.Fail("رقم مقعد مكرر في نفس الحفظة — رتّب المقاعد بلا تكرار.", "duplicate_seat");

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            foreach (var r in rows)
            {
                var res = await UpdateTicketAsync(r.TicketId, r.PassengerName, r.PassengerPhone, r.SeatNumber,
                    r.BoardStationId, r.AlightStationId, r.Note, r.Price, null, null, actor, ct,
                    r.PaidCash, r.PaidWallet, r.PaidInsta, r.PaidSub, r.BoardingTime, r.Bags);
                if (!res.Succeeded)
                {
                    await tx.RollbackAsync(ct);
                    _db.ChangeTracker.Clear();
                    return OperationResult.Fail($"كرسي {r.SeatNumber}: {res.Error}", res.Code);
                }
            }
            await tx.CommitAsync(ct);
            return OperationResult.Ok();
        }
        catch
        {
            await tx.RollbackAsync(ct);
            _db.ChangeTracker.Clear();
            throw;
        }
    }

    /// <summary>بحث في التذاكر مع بيانات الرحلة والمكتب (للتصدير والتقارير).</summary>
    public async Task<IReadOnlyList<TicketRow>> SearchTicketsAsync(int? officeId, int? tripId, CancellationToken ct = default)
    {
        var query = from ticket in _db.Tickets.AsNoTracking()
                    join trip in _db.Trips.AsNoTracking() on ticket.TripId equals trip.Id
                    join office in _db.Offices.AsNoTracking() on trip.OfficeId equals office.Id
                    select new { Ticket = ticket, TripCode = trip.Code, trip.LineName, OfficeName = office.Name, TripDate = trip.DepartureAtUtc };

        if (officeId is not null) query = query.Where(x => x.Ticket.OfficeId == officeId);
        if (tripId is not null) query = query.Where(x => x.Ticket.TripId == tripId);

        return await query.OrderByDescending(x => x.Ticket.Id).Take(5000)
            .Select(x => new TicketRow(x.Ticket, x.TripCode, x.LineName, x.OfficeName, x.TripDate, x.Ticket.IssuedAtUtc))
            .ToListAsync(ct);
    }

    /// <summary>
    /// «+ إضافة مقعد للحجز» (طلب المالك ٢٤ ديسمبر، داخل نفس التذكرة): يُضاف مقعد إلى حجز قائم
    /// بنفس مجموعة الحجز (Group)، فيبقى حجزًا واحدًا بدَين واحد. المدفوع على المقعد المضاف وحده
    /// يُقيَّد في الخزينة بحركته (وصفر = بلا حركة)، والقيد يُسجَّل على المقعد المضاف فقط.
    /// الاسم والهاتف والمحطتان تُؤخذ من الحجز إن لم تُحدَّد، ويجوز أن تكون لراكب آخر.
    /// </summary>
    public async Task<OperationResult<Ticket>> AddSeatToBookingAsync(int anchorTicketId, AddSeatInput input,
        Actor actor, CancellationToken ct = default)
    {
        var anchor = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == anchorTicketId, ct);
        if (anchor is null) return OperationResult<Ticket>.Fail("التذكرة غير موجودة.", "not_found");
        if (anchor.Status == TicketStatus.Cancelled)
            return OperationResult<Ticket>.Fail("هذه التذكرة ملغاة — لا يُضاف مقعد لحجز ملغى.", "cancelled");
        if (input.SeatNumber <= 0)
            return OperationResult<Ticket>.Fail("اختر رقم الكرسي الذي يُضاف للحجز.", "invalid_seat");

        var key = anchor.Group ?? anchor.TicketNumber;
        var group = await _db.Tickets.AsNoTracking()
            .Where(t => (t.Group ?? t.TicketNumber) == key)
            .ToListAsync(ct);
        if (group.Any(t => t.SeatNumber == input.SeatNumber && t.Status != TicketStatus.Cancelled))
            return OperationResult<Ticket>.Fail($"الكرسي رقم {input.SeatNumber} داخل هذا الحجز بالفعل.", "seat_in_group");
        if (group.Count >= 20)
            return OperationResult<Ticket>.Fail("أقصى عدد مقاعد الحجز ٢٠.", "too_many");

        // خزنة الحجز الأصلي: يُقيَّد مدفوع المقعد المضاف في نفس الخزنة التي دخلها مال الحجز.
        var boxId = input.CashBoxId;
        if (boxId is null)
            boxId = await _db.TreasuryTransactions.AsNoTracking()
                .Where(m => m.TicketId == anchor.Id && m.Direction == LedgerDirection.In && m.CashBoxId != null)
                .OrderBy(m => m.Id).Select(m => m.CashBoxId).FirstOrDefaultAsync(ct);

        var request = new BookSeatRequest
        {
            TripId = anchor.TripId,
            SeatNumber = input.SeatNumber,
            Group = key,
            PassengerName = string.IsNullOrWhiteSpace(input.PassengerName) ? (anchor.PassengerName ?? string.Empty) : input.PassengerName!,
            PassengerPhone = string.IsNullOrWhiteSpace(input.PassengerPhone) ? anchor.PassengerPhone : input.PassengerPhone,
            BoardStationId = input.BoardStationId is > 0 ? input.BoardStationId : anchor.BoardStationId,
            AlightStationId = input.AlightStationId is > 0 ? input.AlightStationId : anchor.AlightStationId,
            BoardingTime = string.IsNullOrWhiteSpace(input.BoardingTime) ? anchor.BoardingTime : input.BoardingTime,
            Price = input.Price is > 0 ? input.Price : null,
            PaidCash = decimal.Round(Math.Max(0m, input.PaidCash ?? 0m), 2),
            PaidWallet = decimal.Round(Math.Max(0m, input.PaidWallet ?? 0m), 2),
            PaidInsta = decimal.Round(Math.Max(0m, input.PaidInsta ?? 0m), 2),
            PaidSub = decimal.Round(Math.Max(0m, input.PaidSub ?? 0m), 2),
            CashBoxId = boxId,
            Note = input.Note
        };
        var result = await BookSeatAsync(request, actor, ct);
        if (!result.Succeeded || result.Value is null) return result;

        _audit.Log(actor, "إضافة مقعد لحجز", "Ticket", result.Value.Id.ToString(),
            $"تذكرة {result.Value.TicketNumber} - كرسي {result.Value.SeatNumber} أُضيف إلى حجز {anchor.TicketNumber} (المجموعة {key})"
            + $" - {result.Value.PassengerName} - السعر {Fmt.Money(result.Value.Price)} - المدفوع {Fmt.Money(result.Value.PaidAmount)}"
            + $" - متبقٍ على المقعد {Fmt.Money(result.Value.DueAmount)}");
        return result;
    }

    /// <summary>مدخلات «إضافة مقعد للحجز».</summary>
    public sealed class AddSeatInput
    {
        public int SeatNumber { get; set; }
        public string? PassengerName { get; set; }
        public string? PassengerPhone { get; set; }
        public int? BoardStationId { get; set; }
        public int? AlightStationId { get; set; }
        public string? BoardingTime { get; set; }
        public decimal? Price { get; set; }
        public decimal? PaidCash { get; set; }
        public decimal? PaidWallet { get; set; }
        public decimal? PaidInsta { get; set; }
        public decimal? PaidSub { get; set; }
        public int? CashBoxId { get; set; }
        public string? Note { get; set; }
    }
}

/// <summary>نتيجة حجز الذهاب والعودة: التذكرتان ومجموعتهما وإجمالي السعر والمدفوع.</summary>
public sealed class RoundTripResult
{
    public Ticket OutTicket { get; set; } = null!;
    public Ticket ReturnTicket { get; set; } = null!;
    public string Group { get; set; } = string.Empty;
    public decimal TotalPrice { get; set; }
    public decimal TotalPaid { get; set; }
}
