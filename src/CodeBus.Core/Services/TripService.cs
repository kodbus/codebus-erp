using System.Data;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

public class TripService
{
    private const int MaxAttempts = 5;
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

        /// <summary>سعر لتر السولار الافتراضي (أمر المالك ٢٦ ديسمبر) حين لا توجد تعبئة مسجَّلة.</summary>
    public const decimal DefaultDieselPrice = 22.5m;

    /// <summary>هامش الربح الافتراضي في اقتراح سعر بيع الرحلة الخارجية (٢٥٪) — قابل للتعديل لكل رحلة.</summary>
    public const decimal DefaultMarginPercent = 25m;

public TripService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>
    /// قراءة صفوف توزيع المقاعد بين المكاتب من النموذج والتحقق منها: كل مكتب مرة واحدة، من/إلى صحيحان،
    /// ولا تداخل بين نطاقين، وكل النطاقات داخل سعة الحافلة. تُحفظ كـ JSON على الرحلة.
    /// </summary>
    private static OperationResult<string?> BuildAlloc(string[]? offices, string[]? froms, string[]? tos, int capacity)
    {
        var map = new Dictionary<int, (int From, int To)>();
        if (offices is null || offices.Length == 0) return OperationResult<string?>.Ok(null);
        for (var i = 0; i < offices.Length; i++)
        {
            var rawOffice = (offices[i] ?? string.Empty).Trim();
            if (rawOffice.Length == 0) continue;
            if (!int.TryParse(rawOffice, out var officeId)) return OperationResult<string?>.Fail("مكتب غير صحيح في توزيع المقاعد.", "invalid_alloc");
            if (!int.TryParse(froms is not null && i < froms.Length ? froms[i] : null, out var f) ||
                !int.TryParse(tos is not null && i < tos.Length ? tos[i] : null, out var t))
                return OperationResult<string?>.Fail("أكمل نطاق كل مكتب: «من» و«إلى» أرقامًا صحيحة.", "invalid_alloc");
            if (f < 1 || t < f || t > capacity)
                return OperationResult<string?>.Fail($"نطاق المكتب يجب أن يكون بين ١ و{capacity}، و«إلى» أكبر من أو يساوي «من».", "invalid_alloc");
            if (map.ContainsKey(officeId))
                return OperationResult<string?>.Fail("المكتب مكرر في توزيع المقاعد.", "invalid_alloc");
            map[officeId] = (f, t);
        }
        if (map.Count == 0) return OperationResult<string?>.Ok(null);

        var list = map.OrderBy(x => x.Value.From).ToList();
        for (var i = 0; i < list.Count - 1; i++)
        {
            if (list[i].Value.To >= list[i + 1].Value.From)
                return OperationResult<string?>.Fail(
                    $"تداخل بين مكتب ({list[i].Value.From}–{list[i].Value.To}) ومكتب ({list[i + 1].Value.From}–{list[i + 1].Value.To}): نطاق كل مكتب يجب أن يكون منفصلًا تمامًا.",
                    "alloc_overlap");
        }
        var json = "{" + string.Join(",", list.Select(x => $"\"{x.Key}\":{{\"f\":{x.Value.From},\"t\":{x.Value.To}}}")) + "}";
        return OperationResult<string?>.Ok(json);
    }

    private static string? BuildShared(string[]? offices)
    {
        if (offices is null || offices.Length == 0) return null;
        var ids = offices.Select(o => int.TryParse((o ?? string.Empty).Trim(), out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
        return ids.Count == 0 ? null : "[" + string.Join(",", ids) + "]";
    }

    /// <summary>نطاق مقاعد المكتب داخل الرحلة، أو null إن لم يكن مخصَّصًا.</summary>
    public static (int From, int To)? AllocOf(string? json, int officeId)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(officeId.ToString(), out var node))
                return (node.GetProperty("f").GetInt32(), node.GetProperty("t").GetInt32());
        }
        catch { /* JSON قديم أو تالف: لا توزيع */ }
        return null;
    }

    public static IReadOnlyList<int> SharedOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<int>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(e => e.GetInt32()).ToList();
        }
        catch { return Array.Empty<int>(); }
    }

    /// <summary>المحطات الوسيطة: "الاسم|الوقت" مفصولة بفاصلة منقوطة. الفارغ يُهمَل.</summary>
    public static string? BuildIntermediate(string[]? names, string[]? times)
    {
        if (names is null || names.Length == 0) return null;
        var parts = new List<string>();
        for (var i = 0; i < names.Length; i++)
        {
            var name = (names[i] ?? string.Empty).Trim();
            if (name.Length == 0) continue;
            var time = times is not null && i < times.Length ? (times[i] ?? string.Empty).Trim() : string.Empty;
            parts.Add(time.Length == 0 ? name : name + "|" + time);
        }
        return parts.Count == 0 ? null : string.Join(";", parts);
    }

    public static IReadOnlyList<(string Name, string Time)> IntermediateOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<(string, string)>();
        var list = new List<(string, string)>();
        foreach (var part in json.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var bits = part.Split('|');
            var name = bits[0].Trim();
            if (name.Length == 0) continue;
            list.Add((name, bits.Length > 1 ? bits[1].Trim() : string.Empty));
        }
        return list;
    }

    public static string? BuildStationIds(int[]? ids)
    {
        if (ids is null || ids.Length == 0) return null;
        var clean = ids.Where(id => id > 0).Distinct().OrderBy(id => id).ToArray();
        return clean.Length == 0 ? null : string.Join(",", clean);
    }

    /// <summary>
    /// قاعدة المالك (٣١ ديسمبر، متفق عليها من ٩–١٠ ديسمبر): الصعود من محطات مجموعة انطلاق الرحلة،
    /// والنزول من محطات المجموعة الأخرى. تُفحص في الخادم لا في الشاشة فقط.
    /// المحطات غير المعروفة (ليست في قائمتي الصعيد/القاهرة) لا تُمنع.
    /// </summary>
    private static (string? Error, string? Code) ValidateStationGroups(CodeBusDbContext db,
        string? origin, string? destination, IReadOnlyList<int> board, IReadOnlyList<int> alight)
    {
        if (board.Count == 0 && alight.Count == 0) return (null, null);
        var cairoToSaid = StationOrdering.IsCairoToSaid(origin, destination);
        var originIsSaid = StationOrdering.IsSaid(origin);
        var originIsCairo = StationOrdering.IsCairo(origin);
        if (!originIsSaid && !originIsCairo) return (null, null);   // اتجاه غير معروف: لا نمنع
        var boardSaid = originIsSaid;
        var ids = board.Concat(alight).Distinct().ToList();
        var names = db.Stations.AsNoTracking().Where(st => ids.Contains(st.Id))
            .Select(st => new { st.Id, st.Name }).ToDictionary(st => st.Id, st => st.Name);
        foreach (var id in board)
        {
            if (!names.TryGetValue(id, out var nm)) continue;
            var isSaid = StationOrdering.IsSaid(nm);
            var isCairo = StationOrdering.IsCairo(nm);
            if (!isSaid && !isCairo) continue;
            if (isSaid != boardSaid)
                return ($"محطة الصعود «{nm}» ليست من مجموعة انطلاق الرحلة ({origin}). رحلة {origin} ← {destination}: الصعود من محطات {(boardSaid ? "الصعيد" : "القاهرة")} فقط.", "board_wrong_group");
        }
        foreach (var id in alight)
        {
            if (!names.TryGetValue(id, out var nm)) continue;
            var isSaid = StationOrdering.IsSaid(nm);
            var isCairo = StationOrdering.IsCairo(nm);
            if (!isSaid && !isCairo) continue;
            if (isSaid == boardSaid)
                return ($"محطة النزول «{nm}» ليست من مجموعة وصول الرحلة ({destination}). رحلة {origin} ← {destination}: النزول إلى محطات {(boardSaid ? "القاهرة" : "الصعيد")} فقط.", "alight_wrong_group");
        }
        return (null, null);
    }

    public static IReadOnlyList<int> StationIdsOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<int>();
        return json.Split(',', StringSplitOptions.RemoveEmptyEntries)
                   .Select(x => int.TryParse(x.Trim(), out var v) ? v : 0)
                   .Where(v => v > 0).ToArray();
    }

    public async Task<OperationResult<Trip>> CreateAsync(Actor actor, CreateTripRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult<Trip>.Fail("إنشاء الرحلات من صلاحية المالك أو المدير فقط.", "forbidden");

        var line = (request.LineName ?? string.Empty).Trim();
        var origin = (request.OriginCity ?? string.Empty).Trim();
        var destination = (request.DestinationCity ?? string.Empty).Trim();

        if (line.Length < 3) return OperationResult<Trip>.Fail("اسم خط السير مطلوب.", "invalid_line");
        if (origin.Length < 2) return OperationResult<Trip>.Fail("مدينة الانطلاق مطلوبة.", "invalid_origin");
        if (destination.Length < 2) return OperationResult<Trip>.Fail("مدينة الوصول مطلوبة.", "invalid_destination");
        if (request.TicketPrice < 0) return OperationResult<Trip>.Fail("سعر التذكرة لا يكون سالبًا.", "invalid_price");
        if (request.DurationMinutes is < 15 or > 1440)
            return OperationResult<Trip>.Fail("مدة الرحلة يجب أن تكون بين ١٥ دقيقة و٢٤ ساعة.", "invalid_duration");
        if (!Fmt.TryParseCairo(request.Date, request.Time, out var departure))
            return OperationResult<Trip>.Fail("تاريخ أو وقت الانطلاق غير صحيح.", "invalid_datetime");

        var office = await ResolveOfficeAsync(actor, request.OfficeId, ct);
        if (!office.Succeeded || office.Value is null)
            return OperationResult<Trip>.Fail(office.Error, office.Code);

        if (request.BusId is null) return OperationResult<Trip>.Fail("اختر الحافلة.", "bus_required");
        if (request.DriverId is null) return OperationResult<Trip>.Fail("اختر السائق.", "driver_required");

        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == request.BusId, ct);
        if (bus is null || !bus.IsActive) return OperationResult<Trip>.Fail("الحافلة غير موجودة أو غير نشطة.", "bus_not_found");
        // المالك والمدير يريان كل المكاتب: لهما أن ينشئا رحلة بأي حافلة (طلب المالك ٢٧ ديسمبر).
        // المنع يبقى لموظف المكتب الذي يحاول استخدام حافلة مكتب آخر.
        if (bus.OfficeId != office.Value.Id && !actor.CanAccessOffice(bus.OfficeId))
            return OperationResult<Trip>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "bus_other_office");

        // البند ١٧ (أمر المالك ٢٨ ديسمبر): الحافلة التي عليها تذكرة صيانة مفتوحة أو قيد العمل لا تُسند لرحلة.
        // الإقفال ينتهي وحده بإغلاق التذكرة — لا زر تجاوز ولا استثناء، والقرار للمالك بقفل التذكرة أو إغلاقها.
        var openTicket = await _db.MaintenanceTickets.AsNoTracking()
            .Where(m => m.BusId == bus.Id && (m.Status == MaintenanceTicketStatus.Open || m.Status == MaintenanceTicketStatus.InProgress))
            .Select(m => new { m.Number, m.FaultType })
            .FirstOrDefaultAsync(ct);
        if (openTicket is not null)
            return OperationResult<Trip>.Fail(
                $"الحافلة {bus.Number} تحت الصيانة (تذكرة {openTicket.Number} — {openTicket.FaultType}). لا تُسند لرحلة قبل إغلاق التذكرة.",
                "bus_under_maintenance");

        var driver = await _db.Drivers.FirstOrDefaultAsync(d => d.Id == request.DriverId, ct);
        if (driver is null || !driver.IsActive) return OperationResult<Trip>.Fail("السائق غير موجود أو غير نشط.", "driver_not_found");
        if (driver.OfficeId != office.Value.Id && !actor.CanAccessOffice(driver.OfficeId))
            return OperationResult<Trip>.Fail("هذا السائق يتبع مكتبًا آخر.", "driver_other_office");

        var arrival = departure.AddMinutes(request.DurationMinutes);

        // المشرف (اختياري): يجب أن يكون في نفس المكتب.
        string? supervisorName = null;
        if (request.SupervisorId is > 0)
        {
            var supervisor = await _db.Supervisors.FirstOrDefaultAsync(x => x.Id == request.SupervisorId, ct);
            if (supervisor is null) return OperationResult<Trip>.Fail("المشرف غير موجود.", "supervisor_not_found");
            if (supervisor.OfficeId is int supOffice && supOffice != office.Value.Id && !actor.CanAccessOffice(supOffice))
                return OperationResult<Trip>.Fail("هذا المشرف يتبع مكتبًا آخر.", "supervisor_other_office");
            supervisorName = supervisor.FullName;
        }

        // توزيع المقاعد بين المكاتب (اختياري).
        var alloc = BuildAlloc(request.AllocOffice, request.AllocFrom, request.AllocTo, bus.SeatCapacity);
        if (!alloc.Succeeded) return OperationResult<Trip>.Fail(alloc.Error, alloc.Code);
        var sharedJson = BuildShared(request.SharedOffice);
        // قاعدة المجموعات (أمر المالك ٣١ ديسمبر): الصعود من مجموعة الانطلاق والنزول من الأخرى — في الخادم.
        var grpCheck = ValidateStationGroups(_db, origin, destination,
            StationIdsOf(BuildStationIds(request.BoardStation)), StationIdsOf(BuildStationIds(request.AlightStation)));
        if (grpCheck.Error is not null) return OperationResult<Trip>.Fail(grpCheck.Error, grpCheck.Code ?? "station_group");


        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                var conflict = await FindConflictAsync(bus.Id, bus.Number, driver.Id, driver.FullName, departure, arrival, null, ct);
                if (conflict is not null)
                    return OperationResult<Trip>.Fail(conflict, "resource_conflict");

                var now = _clock.UtcNow;
                // كود الرحلة فريد: نُعيد التوليد إن كان مستخدمًا (كان يتصادم أحيانًا في الاختبارات المتوازية).
                var codePrefix = $"R-{Fmt.ToCairo(now):yyyyMMdd}-";
                // أمر المالك ٢:١٨ ص: الرحلة ترث مجموعة خطها، ثم مجموعة مكتبها.
                var routeGroup = await (from rt in _db.Routes.AsNoTracking()
                                        join f in _db.Stations.AsNoTracking() on rt.FromStationId equals f.Id
                                        join d in _db.Stations.AsNoTracking() on rt.ToStationId equals d.Id
                                        where rt.Group != null && rt.Group != "" && f.Name == origin && d.Name == destination
                                        select rt.Group).FirstOrDefaultAsync(ct);
                var code = codePrefix + Random.Shared.Next(1000, 9999);
                for (var tries = 0; tries < 40 && await _db.Trips.AsNoTracking().AnyAsync(t => t.Code == code, ct); tries++)
                    code = codePrefix + Random.Shared.Next(1000, 99999);
                var trip = new Trip
                {
                    Code = code,
                    LineName = line,
                    OriginCity = origin,
                    DestinationCity = destination,
                    DepartureAtUtc = departure,
                    ArrivalAtUtc = arrival,
                    BusNumber = bus.Number,
            SupervisorId = request.SupervisorId is > 0 ? request.SupervisorId : null,
            SupervisorName = supervisorName,
            DriverPay = decimal.Round(request.DriverPay < 0 ? 0 : request.DriverPay, 2),
            SupervisorPay = decimal.Round(request.SupervisorPay < 0 ? 0 : request.SupervisorPay, 2),
            SeatAllocJson = alloc.Value,
            SharedOfficesJson = sharedJson,
            IntermediateStationsJson = BuildIntermediate(request.IntermediateName, request.IntermediateTime),
            BoardStationsJson = BuildStationIds(request.BoardStation),
            AlightStationsJson = BuildStationIds(request.AlightStation),
                    BusId = bus.Id,
                    DriverId = driver.Id,
                    OfficeId = office.Value.Id,
                    Group = string.IsNullOrWhiteSpace(routeGroup) ? office.Value.Group : routeGroup,
                    SeatCapacity = bus.SeatCapacity,
                    TicketPrice = decimal.Round(request.TicketPrice, 2),
                    Status = TripStatus.Scheduled,
                    Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes!.Trim(),
                    IsExternal = request.IsExternal,
                    IsCharter = request.IsCharter,
                    ExtRoundTrip = request.IsExternal && request.ExtRoundTrip,
                    ExtAgentCommission = request.IsExternal ? request.ExtAgentCommission : null,
                    ExtMarginPercent = request.IsExternal ? request.ExtMarginPercent : null,
                    ExtSalePrice = request.IsExternal ? request.ExtSalePrice : null,
                    CharterEntity = string.IsNullOrWhiteSpace(request.CharterEntity) ? null : request.CharterEntity!.Trim(),
                    CreatedAtUtc = now,
                    CreatedByUserId = actor.UserId
                };

                _db.Trips.Add(trip);
                await _db.SaveChangesAsync(ct);
                _audit.Log(actor, "إنشاء رحلة", "Trip", trip.Id.ToString(),
                    $"رحلة {trip.Code} - {trip.LineName} - {Fmt.DateTime12(trip.DepartureAtUtc)} - حافلة {bus.Number} - سائق {driver.FullName} - {trip.SeatCapacity} كرسيًا - {Fmt.Money(trip.TicketPrice)}");
                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return OperationResult<Trip>.Ok(trip);
            }
            catch (Exception ex) when (DbErrors.IsTransientLock(ex) && attempt < MaxAttempts)
            {
                _db.ChangeTracker.Clear();
                await Task.Delay(25 * attempt + Random.Shared.Next(0, 40), ct);
            }
        }

        return OperationResult<Trip>.Fail("الخدمة مشغولة الآن، أعد المحاولة بعد لحظات.", "busy");
    }

    private async Task<string?> FindConflictAsync(int busId, string busNumber, int driverId, string driverName,
        DateTime start, DateTime end, int? excludeTripId, CancellationToken ct)
    {
        var overlapping = _db.Trips.AsNoTracking()
            .Where(t => t.Status != TripStatus.Cancelled
                        && (excludeTripId == null || t.Id != excludeTripId)
                        && t.DepartureAtUtc < end
                        && t.ArrivalAtUtc > start);

        var busClash = await overlapping.Where(t => t.BusId == busId)
            .Select(t => new { t.Code, t.DepartureAtUtc, t.ArrivalAtUtc })
            .FirstOrDefaultAsync(ct);
        if (busClash is not null)
            return $"الحافلة {busNumber} مشغولة في الرحلة {busClash.Code} من {Fmt.Time12(busClash.DepartureAtUtc)} إلى {Fmt.Time12(busClash.ArrivalAtUtc)}. اختر حافلة أخرى أو وقتًا آخر.";

        var driverClash = await overlapping.Where(t => t.DriverId == driverId)
            .Select(t => new { t.Code, t.DepartureAtUtc, t.ArrivalAtUtc })
            .FirstOrDefaultAsync(ct);
        if (driverClash is not null)
            return $"السائق {driverName} مشغول في الرحلة {driverClash.Code} من {Fmt.Time12(driverClash.DepartureAtUtc)} إلى {Fmt.Time12(driverClash.ArrivalAtUtc)}. اختر سائقًا آخر أو وقتًا آخر.";

        return null;
    }

    private async Task<OperationResult<Office>> ResolveOfficeAsync(Actor actor, int? requestedOfficeId, CancellationToken ct)
    {
        int officeId;
        if (actor.SeesAllOffices)
        {
            if (requestedOfficeId is null) return OperationResult<Office>.Fail("اختر المكتب.", "office_required");
            officeId = requestedOfficeId.Value;
        }
        else
        {
            if (actor.OfficeId is null) return OperationResult<Office>.Fail("حسابك غير مرتبط بمكتب. راجع المالك.", "no_office");
            officeId = actor.OfficeId.Value;
        }

        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == officeId, ct);
        if (office is null) return OperationResult<Office>.Fail("المكتب غير موجود.", "office_not_found");
        if (!office.IsActive) return OperationResult<Office>.Fail("المكتب غير نشط.", "office_inactive");
        return OperationResult<Office>.Ok(office);
    }

    /// <summary>
    /// تعديل رحلة قائمة: لا يُنقص السعة عن عدد المقاعد المحجوزة، ولا يُنقل إلى حافلة أصغر،
    /// ولا يُعدَّل سعر تذكرة صدرت (السعر الجديد يسري على التذاكر الجديدة فقط).
    /// </summary>
    public async Task<OperationResult> UpdateAsync(Actor actor, int tripId, CreateTripRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult.Fail("تعديل الرحلة من صلاحية المالك أو المدير أو المحاسب.", "forbidden");

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult.Fail("هذه الرحلة لمكتب آخر.", "forbidden");
        // أمر المالك ٣١ ديسمبر: «يمكن تعديل الرحلة في أي وقت» — المالك والمدير يعدّلان حتى الرحلة المغلقة أو المنطلقة.
        var anytimeEditor = actor.Role == Role.Owner || actor.Role == Role.Manager;
        if (trip.Status == TripStatus.Completed && !anytimeEditor)
            return OperationResult.Fail("الرحلة مكتملة — تعديلها بعد الإغلاق للمالك أو المدير فقط.", "trip_completed");
        if (trip.Status == TripStatus.Cancelled)
            return OperationResult.Fail("الرحلة ملغاة ولا تُعدَّل. أعد فتحها أولًا.", "trip_cancelled");

        // القيم قبل التعديل — لسطر التدقيق (أمر المالك ٣١ ديسمبر).
        var beforeDeparture = trip.DepartureAtUtc;
        var beforeBus = trip.BusNumber;
        var beforeDriverId = trip.DriverId;
        var beforeLine = trip.LineName;
        var beforeStatus = trip.Status;

        var line = (request.LineName ?? string.Empty).Trim();
        if (line.Length < 3) return OperationResult.Fail("اسم الخط مطلوب.", "invalid_line");
        if (!Fmt.TryParseCairo(request.Date, request.Time, out var departure))
            return OperationResult.Fail("تاريخ أو وقت الانطلاق غير صحيح.", "invalid_datetime");
        if (request.TicketPrice < 0) return OperationResult.Fail("سعر التذكرة غير صحيح.", "invalid_price");

        var sold = await _db.SeatAllocations.CountAsync(a => a.TripId == tripId, ct);
        var bus = request.BusId is null ? null : await _db.Buses.FirstOrDefaultAsync(b => b.Id == request.BusId, ct);
        var capacity = bus?.SeatCapacity ?? request.SeatCapacity;
        if (capacity < sold)
            return OperationResult.Fail($"الحافلة المختارة سعتها {capacity} والمحجوز {sold}. اختر حافلة أكبر.", "capacity_below_sold");

        trip.LineName = line;
        trip.OriginCity = (request.OriginCity ?? trip.OriginCity).Trim();
        trip.DestinationCity = (request.DestinationCity ?? trip.DestinationCity).Trim();
        // تغيير الميعاد: يُحفظ الموعد السابق على كل تذكرة صادرة، مع من غيّره ومتى.
        if (trip.DepartureAtUtc != departure)
        {
            var previous = trip.DepartureAtUtc;
            var nowChange = _clock.UtcNow;
            var tickets = await _db.Tickets.Where(x => x.TripId == trip.Id && x.Status == TicketStatus.Issued).ToListAsync(ct);
            foreach (var tk in tickets)
            {
                tk.PreviousDepartureAtUtc = previous;
                tk.ScheduleChangedAtUtc = nowChange;
                tk.ScheduleChangedBy = actor.UserName;
            }
        }
        trip.DepartureAtUtc = departure;
        trip.ArrivalAtUtc = departure.AddMinutes(request.DurationMinutes <= 0 ? 180 : request.DurationMinutes);
        trip.SeatCapacity = capacity;
        trip.TicketPrice = decimal.Round(request.TicketPrice, 2);
        if (request.BusId is not null) trip.BusId = request.BusId;
        if (request.DriverId is not null) trip.DriverId = request.DriverId;
        if (bus is not null) trip.BusNumber = bus.Number;
        trip.IsExternal = request.IsExternal;
        trip.IsCharter = request.IsCharter;
        if (request.IsExternal)
        {
            trip.ExtRoundTrip = request.ExtRoundTrip;
            if (request.ExtAgentCommission is not null) trip.ExtAgentCommission = decimal.Round(request.ExtAgentCommission.Value, 2);
            if (request.ExtMarginPercent is not null) trip.ExtMarginPercent = decimal.Round(request.ExtMarginPercent.Value, 2);
            if (request.ExtSalePrice is not null) trip.ExtSalePrice = decimal.Round(request.ExtSalePrice.Value, 2);
        }
        trip.CharterEntity = string.IsNullOrWhiteSpace(request.CharterEntity) ? null : request.CharterEntity!.Trim();
        // الرحلة الخاصة لا تُباع مقاعدها للجمهور — تُغلق للبيع العام عند وسمها.
        if (request.IsCharter) trip.Bookable = false;

        if (request.SupervisorId is > 0)
        {
            var supervisor = await _db.Supervisors.FirstOrDefaultAsync(x => x.Id == request.SupervisorId, ct);
            if (supervisor is null) return OperationResult.Fail("المشرف غير موجود.", "supervisor_not_found");
            if (supervisor.OfficeId is int supOffice2 && supOffice2 != trip.OfficeId && !actor.CanAccessOffice(supOffice2)) return OperationResult.Fail("هذا المشرف يتبع مكتبًا آخر.", "supervisor_other_office");
            trip.SupervisorId = supervisor.Id;
            trip.SupervisorName = supervisor.FullName;
        }
        else if (request.SupervisorId is null)
        {
            trip.SupervisorId = null;
            trip.SupervisorName = null;
        }

        var allocUpdate = BuildAlloc(request.AllocOffice, request.AllocFrom, request.AllocTo, capacity);
        if (!allocUpdate.Succeeded) return OperationResult.Fail(allocUpdate.Error, allocUpdate.Code);
        trip.SeatAllocJson = allocUpdate.Value;
        trip.SharedOfficesJson = BuildShared(request.SharedOffice);
        trip.IntermediateStationsJson = BuildIntermediate(request.IntermediateName, request.IntermediateTime);
        // قاعدة المجموعات في التعديل أيضًا (أمر المالك ٣١ ديسمبر).
        var grpUpd = ValidateStationGroups(_db, trip.OriginCity, trip.DestinationCity,
            StationIdsOf(BuildStationIds(request.BoardStation)), StationIdsOf(BuildStationIds(request.AlightStation)));
        if (grpUpd.Error is not null) return OperationResult.Fail(grpUpd.Error, grpUpd.Code ?? "station_group");
        trip.BoardStationsJson = BuildStationIds(request.BoardStation);
        trip.AlightStationsJson = BuildStationIds(request.AlightStation);
        trip.DriverPay = decimal.Round(request.DriverPay < 0 ? 0 : request.DriverPay, 2);
        trip.SupervisorPay = decimal.Round(request.SupervisorPay < 0 ? 0 : request.SupervisorPay, 2);

        // سطر تدقيق مفصّل (أمر المالك ٣١ ديسمبر): من عدّل، ومتى، والقيم قبل وبعد.
        var changes = new List<string>();
        if (beforeDeparture != trip.DepartureAtUtc) changes.Add($"الانطلاق: {Fmt.DateTime12(beforeDeparture)} ← {Fmt.DateTime12(trip.DepartureAtUtc)}");
        if (!string.Equals(beforeBus, trip.BusNumber, StringComparison.Ordinal)) changes.Add($"الحافلة: {beforeBus} ← {trip.BusNumber}");
        if (beforeDriverId != trip.DriverId) changes.Add($"السائق: رقم {beforeDriverId?.ToString() ?? "—"} ← رقم {trip.DriverId?.ToString() ?? "—"}");
        if (!string.Equals(beforeLine, trip.LineName, StringComparison.Ordinal)) changes.Add($"الخط: {beforeLine} ← {trip.LineName}");
        _audit.Log(actor, "تعديل رحلة", "Trip", trip.Id.ToString(),
            $"{trip.LineName} — {Fmt.DateTime12(trip.DepartureAtUtc)}"
            + (changes.Count > 0 ? " · " + string.Join(" · ", changes) : " · بلا تغيير في الموعد/الحافلة/السائق"));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// تأخير الرحلة من نافذة إبلاغ الركاب: يزيد موعد الانطلاق بالمدة المختارة، ويحفظ الموعد السابق على كل
    /// تذكرة صادرة مع مَن غيّره ومتى (كما في «تغيير الميعاد»)، ويُسجَّل في التدقيق. لا يعمل على رحلة انتهى موعدها.
    /// </summary>
    public async Task<OperationResult<(DateTime PreviousUtc, DateTime NextUtc)>> DelayAsync(Actor actor, int tripId, int minutes, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ChangeTripStatus))
            return OperationResult<(DateTime, DateTime)>.Fail("تعديل موعد الرحلة من صلاحية المالك أو المدير فقط.", "forbidden");
        if (minutes < 1 || minutes > 1440)
            return OperationResult<(DateTime, DateTime)>.Fail("مدة التأخير يجب أن تكون بين ١ و١٤٤٠ دقيقة.", "invalid_minutes");

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<(DateTime, DateTime)>.Fail("الرحلة غير موجودة.", "trip_not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult<(DateTime, DateTime)>.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");
        if (trip.Status == TripStatus.Cancelled) return OperationResult<(DateTime, DateTime)>.Fail("الرحلة ملغاة — لا تُؤجَّل.", "trip_cancelled");
        if (trip.Status == TripStatus.Completed) return OperationResult<(DateTime, DateTime)>.Fail("الرحلة مكتملة — لا تُؤجَّل.", "trip_completed");

        var previous = trip.DepartureAtUtc;
        if (previous <= _clock.UtcNow)
            return OperationResult<(DateTime, DateTime)>.Fail("انتهت الرحلة — لا يمكن إبلاغ الركاب بتأخر رحلة انتهى موعدها.", "trip_departed");

        var next = previous.AddMinutes(minutes);
        var nowChange = _clock.UtcNow;
        var tickets = await _db.Tickets.Where(x => x.TripId == trip.Id && x.Status == TicketStatus.Issued).ToListAsync(ct);
        foreach (var tk in tickets)
        {
            tk.PreviousDepartureAtUtc = previous;
            tk.ScheduleChangedAtUtc = nowChange;
            tk.ScheduleChangedBy = actor.UserName;
        }

        trip.DepartureAtUtc = next;
        trip.ArrivalAtUtc = trip.ArrivalAtUtc.AddMinutes(minutes);
        _audit.Log(actor, "تأخير رحلة", "Trip", trip.Id.ToString(),
            $"رحلة {trip.Code}: تأجيل {minutes} دقيقة — {Fmt.DateTime12(previous)} ← {Fmt.DateTime12(next)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<(DateTime, DateTime)>.Ok((previous, next));
    }

    /// <summary>
    /// البند ٦ — «تغيير الجدول ومعرفة المتأثرين»: مَن صدرت له تذكرة قبل تغيير موعد الرحلة.
    /// يشمل التغيير من نافذة التأخير ومن شاشة تعديل الرحلة (كلاهما يحفظ الموعد السابق على التذكرة).
    /// قراءة فقط، مرتّبة بالكرسي، ومحجوبة عن مكتب آخر.
    /// </summary>
    public async Task<IReadOnlyList<ScheduleAffectedRow>> ScheduleAffectedAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null || !actor.CanAccessOffice(trip.OfficeId)) return Array.Empty<ScheduleAffectedRow>();
        return await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.Status == TicketStatus.Issued && t.ScheduleChangedAtUtc != null)
            .OrderBy(t => t.SeatNumber)
            .Select(t => new ScheduleAffectedRow(t.Id, t.TicketNumber, t.PassengerName, t.PassengerPhone,
                t.SeatNumber, t.PreviousDepartureAtUtc, t.ScheduleChangedAtUtc, t.ScheduleChangedBy))
            .ToListAsync(ct);
    }

    /// <summary>حذف الرحلات الملغاة التي لا تذاكر سارية عليها — للمالك والمدير، ويُسجَّل في سجل التدقيق.</summary>
    /// <summary>سبب منع حذف كل رحلة ملغاة، بالعربية، ليُعرض للمالك بصراحة بدل رسالة واحدة مضلِّلة.</summary>
    /// <summary>
    /// قيد عكسي لكل حركة مالية على الرحلة (لا حذف ولا تعديل مبلغ): حركة معاكسة بنفس المبلغ والمرجع
    /// وقيد يومية معاكس، والأصل يبقى معلَّمًا «ملغاة». يُرجع الحركات التي عُكست.
    /// </summary>
    private async Task<List<TreasuryTransaction>> ReverseTripMovementsAsync(Actor actor, Trip trip, CancellationToken ct,
        bool expensesOnly = false)
    {
        // قرار المالك ٣٠ ديسمبر («الصح»): إلغاء رحلة رُحّل ركابها لا يعكس إيراد التذاكر المنقولة،
        // ويعكس مصروفات الرحلة وحدها. لذلك تُستثنى الحركات المرتبطة بتذكرة (TicketId != null) عند الطلب.
        var originals = await _db.TreasuryTransactions
            .Where(t => t.TripId == trip.Id && t.ReversedAtUtc == null && t.ReversalOfTransactionId == null
                        && (!expensesOnly || t.TicketId == null))
            .ToListAsync(ct);
        if (originals.Count == 0) return originals;

        var now = _clock.UtcNow;
        var why = $"إلغاء رحلة {trip.Code}";
        var made = new List<TreasuryTransaction>();
        foreach (var t in originals)
        {
            var rev = new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = t.Direction == LedgerDirection.In ? LedgerDirection.Out : LedgerDirection.In,
                Amount = t.Amount,
                Category = "قيد عكسي",
                Description = $"إلغاء رحلة {trip.Code} — عكس حركة #{t.Id} ({t.Category}: {t.Description})",
                TripId = t.TripId,
                TicketId = t.TicketId,
                UserId = actor.UserId,
                ReferenceNumber = $"REV-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                OfficeId = t.OfficeId,
                ReversalOfTransactionId = t.Id
            };
            _db.TreasuryTransactions.Add(rev);
            made.Add(rev);
            t.ReversedAtUtc = now;
            t.ReversalReason = why;
        }
        await _db.SaveChangesAsync(ct);

        // قيد اليومية للحركات العكسية: نفس تخطيط الحركة الأصلية بمدين/دائن معكوسين.
        foreach (var rev in made)
        {
            var (dr, cr, memo) = await TreasuryPostingService.MapAsync(_db, rev, ct);
            if (dr is null || cr is null) continue;
            var entry = new JournalEntry
            {
                EntryDate = Fmt.ToCairo(now).ToString("yyyy-MM-dd"),
                CreatedAtUtc = now,
                Memo = $"قيد عكسي — إلغاء رحلة {trip.Code} — {memo}",
                SourceType = TreasuryPostingService.SourceType,
                SourceId = rev.Id.ToString(),
                OfficeId = rev.OfficeId,
                CreatedBy = actor.UserName,
                Reference = rev.ReferenceNumber
            };
            entry.Lines.Add(new JournalLine { AccountCode = dr, Debit = rev.Amount, Credit = 0m, Memo = memo });
            entry.Lines.Add(new JournalLine { AccountCode = cr, Debit = 0m, Credit = rev.Amount, Memo = memo });
            _db.JournalEntries.Add(entry);
        }
        await _db.SaveChangesAsync(ct);
        return made;
    }

    public async Task<Dictionary<int, string>> PurgeBlockersAsync(Actor actor, CancellationToken ct = default)
    {
        var result = new Dictionary<int, string>();
        var cancelled = await _db.Trips.Where(t => t.Status == TripStatus.Cancelled).ToListAsync(ct);
        if (cancelled.Count == 0) return result;
        var ids = cancelled.Select(t => t.Id).ToList();

        var activeTickets = await _db.Tickets.AsNoTracking()
            .Where(t => ids.Contains(t.TripId) && t.Status != TicketStatus.Cancelled)
            .GroupBy(t => t.TripId).Select(g => new { TripId = g.Key, Count = g.Count() }).ToListAsync(ct);
        var ticketMap = activeTickets.ToDictionary(x => x.TripId, x => x.Count);

        // حماية الإيراد (أمر main ٢٨ ديسمبر): رحلة عليها حركة مالية أو قيد لا تُمحى.
        var moves = await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TripId != null && ids.Contains(m.TripId.Value))
            .Select(m => new { m.Id, TripId = m.TripId!.Value, m.Amount, m.Direction })
            .ToListAsync(ct);
        var moveIds = moves.Select(m => m.Id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entryIds = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null && moveIds.Contains(e.SourceId!))
            .Select(e => new { e.SourceId }).ToListAsync(ct);
        var entriesByMove = entryIds.GroupBy(e => e.SourceId!).ToDictionary(g => g.Key, g => g.Count());

        foreach (var t in cancelled)
        {
            var reasons = new List<string>();
            if (!actor.CanAccessOffice(t.OfficeId)) reasons.Add("تخص مكتبًا آخر");
            if (ticketMap.TryGetValue(t.Id, out var n) && n > 0) reasons.Add($"عليها {n} تذكرة سارية");

            var tripMoves = moves.Where(m => m.TripId == t.Id).ToList();
            if (tripMoves.Count > 0)
            {
                var amount = tripMoves.Sum(m => m.Direction == LedgerDirection.In ? m.Amount : -m.Amount);
                var entries = tripMoves.Sum(m => entriesByMove.TryGetValue(m.Id.ToString(), out var c) ? c : 0);
                reasons.Add($"عليها {tripMoves.Count} حركة مالية بمبلغ {Fmt.Money(amount)}" +
                            (entries > 0 ? $" و{entries} قيد في اليومية" : "") +
                            " — تُلغى بقيد عكسي ولا تُمحى");
            }

            if (reasons.Count > 0) result[t.Id] = string.Join(" و", reasons);
        }
        return result;
    }

    public async Task<OperationResult> ChangeStatusAsync(Actor actor, int tripId, TripStatus status, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ChangeTripStatus))
            return OperationResult.Fail("تغيير حالة الرحلة من صلاحية المالك أو المدير فقط.", "forbidden");

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");
        if (trip.Status == status) return OperationResult.Fail("الرحلة في هذه الحالة بالفعل.", "no_change");

        // الدفعة ب (أمر المالك ٢٨ ديسمبر): لا انطلاق بلا فحص ما قبل الرحلة موقّع.
        // المنع يُسجَّل في التدقيق باسم من حاول، ويُذكر المسار الذي يسجّل منه الفحص.
        if (status == TripStatus.Departed)
        {
            var checkDone = await _db.PreTripChecks.AsNoTracking()
                .AnyAsync(c => c.TripId == tripId && c.Status != "draft", ct);
            if (!checkDone)
            {
                _audit.Log(actor, "منع انطلاق بلا فحص", "Trip", trip.Id.ToString(),
                    $"رحلة {trip.Code} — حاول {actor.UserName} تغيير الحالة إلى «انطلقت» بلا فحص ما قبل الرحلة موقّع.");
                await _db.SaveChangesAsync(ct);
                return OperationResult.Fail(
                    "لا انطلاق بلا فحص ما قبل الرحلة. سجّل الفحص ووقّعه أولًا من شاشة «فحص ما قبل الرحلة»، ثم أعد المحاولة.",
                    "pretrip_required");
            }
        }

        // الإلغاء لا يمحو المال: رحلة عليها حركة مالية تُلغى بقيد عكسي يُحفظ الأصل ويظهر في اليومية.
        if (status == TripStatus.Cancelled)
        {
            var reversed = await ReverseTripMovementsAsync(actor, trip, ct);
            if (reversed.Count > 0)
                _audit.Log(actor, "إلغاء رحلة بقيد عكسي", "Trip", trip.Id.ToString(),
                    $"رحلة {trip.Code} — أُلغيت {reversed.Count} حركة مالية بقيد عكسي بمبلغ {Fmt.Money(reversed.Sum(x => x.Amount))}؛ الأصل محفوظ في اليومية");
        }

        var before = trip.Status;
        trip.Status = status;
        // مؤشر التزام السائق: يُسجَّل وقت الانطلاق الفعلي مرة واحدة عند أول انتقال إلى «انطلقت».
        if (status == TripStatus.Departed && trip.DepartedAtUtc is null) trip.DepartedAtUtc = _clock.UtcNow;
        // فكرة المالك ٦: تُختم مسافة الجهاز لحظة الانطلاق، وتُحسب الفعلية عند الإغلاق — من GPS لا من عدّاد السيارة.
        if (status == TripStatus.Departed && trip.GpsStartKm is null)
            trip.GpsStartKm = await DeviceKmAsync(trip.BusId, ct);
        if (status == TripStatus.Completed && trip.GpsActualKm is null)
        {
            var endKm = await DeviceKmAsync(trip.BusId, ct);
            if (endKm is decimal e && trip.GpsStartKm is decimal st && e >= st)
                trip.GpsActualKm = decimal.Round(e - st, 1);
        }
        _audit.Log(actor, "تغيير حالة رحلة", "Trip", trip.Id.ToString(), $"رحلة {trip.Code}: {before.Ar()} ← {status.Ar()}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// إلغاء رحلة بعد ترحيل ركابها (قرار المالك ٣٠ ديسمبر): يعكس **مصروفات الرحلة وحدها**،
    /// ولا يمسّ إيراد التذاكر المنقولة ولا المرتجعات المرتبطة بتذكرة. الأصل محفوظ في اليومية بقيد عكسي.
    /// </summary>
    public async Task<OperationResult<(int Count, decimal Amount)>> CancelExpensesOnlyAsync(Actor actor, int tripId,
        CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ChangeTripStatus))
            return OperationResult<(int, decimal)>.Fail("إلغاء الرحلة من صلاحية المالك أو المدير فقط.", "forbidden");
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<(int, decimal)>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId))
            return OperationResult<(int, decimal)>.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");
        if (trip.Status == TripStatus.Cancelled)
            return OperationResult<(int, decimal)>.Ok((0, 0m));
        var reversed = await ReverseTripMovementsAsync(actor, trip, ct, expensesOnly: true);
        var before = trip.Status;
        trip.Status = TripStatus.Cancelled;
        _audit.Log(actor, "إلغاء رحلة بعد الترحيل", "Trip", trip.Id.ToString(),
            $"رحلة {trip.Code}: {before.Ar()} ← ملغاة · عُكست مصروفات فقط: {reversed.Count} حركة بمبلغ {Fmt.Money(reversed.Sum(x => x.Amount))} · إيراد التذاكر المنقولة لم يُعكس");
        await _db.SaveChangesAsync(ct);
        return OperationResult<(int, decimal)>.Ok((reversed.Count, decimal.Round(reversed.Sum(x => x.Amount), 2)));
    }

    /// <summary>
    /// تسجيل الأوقات الفعلية للرحلة (أمر main ٢٨ ديسمبر): وقت الإقلاع ووقت الوصول.
    /// يسجّلها المشرف أو المدير (لا موظف الحجز)، ولا يُقبل وصول قبل إقلاع.
    /// </summary>
    public async Task<OperationResult> SetActualTimesAsync(Actor actor, int tripId, DateTime? departedAtUtc,
        DateTime? arrivedAtUtc, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Supervisor))
            return OperationResult.Fail("تسجيل الأوقات الفعلية للمشرف أو المدير، لا لموظف الحجز.", "forbidden");
        if (departedAtUtc is null && arrivedAtUtc is null)
            return OperationResult.Fail("لم يُدخل أي وقت.", "empty");

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (trip.Status == TripStatus.Cancelled)
            return OperationResult.Fail("الرحلة ملغاة — لا تُسجَّل لها أوقات فعلية.", "cancelled");

        var departed = departedAtUtc ?? trip.DepartedAtUtc;
        var arrived = arrivedAtUtc ?? trip.ArrivedAtUtc;
        if (arrivedAtUtc is not null && departed is null)
            return OperationResult.Fail("لا وصول بلا إقلاع: سجّل وقت الإقلاع الفعلي أولًا.", "arrival_before_departure");
        if (arrived is not null && departed is not null && arrived < departed)
            return OperationResult.Fail(
                $"وقت الوصول الفعلي ({Fmt.DateTime12(arrived.Value)}) قبل وقت الإقلاع الفعلي ({Fmt.DateTime12(departed.Value)}) — لا يُقبل.",
                "arrival_before_departure");

        var changed = new List<string>();
        if (departedAtUtc is not null && trip.DepartedAtUtc != departedAtUtc)
        {
            trip.DepartedAtUtc = departedAtUtc;
            changed.Add($"الإقلاع الفعلي {Fmt.DateTime12(departedAtUtc.Value)}");
        }
        if (arrivedAtUtc is not null && trip.ArrivedAtUtc != arrivedAtUtc)
        {
            trip.ArrivedAtUtc = arrivedAtUtc;
            changed.Add($"الوصول الفعلي {Fmt.DateTime12(arrivedAtUtc.Value)}");
        }
        if (changed.Count == 0) return OperationResult.Ok();

        var depDelay = trip.DepartedAtUtc is DateTime d ? (int)Math.Round((d - trip.DepartureAtUtc).TotalMinutes) : (int?)null;
        var arrDelay = trip.ArrivedAtUtc is DateTime a ? (int)Math.Round((a - trip.ArrivalAtUtc).TotalMinutes) : (int?)null;
        _audit.Log(actor, "تسجيل الأوقات الفعلية لرحلة", "Trip", trip.Id.ToString(),
            $"رحلة {trip.Code}: {string.Join(" · ", changed)}" +
            (depDelay is int x ? $" · تأخير الإقلاع {x} دقيقة" : "") +
            (arrDelay is int y ? $" · تأخير الوصول {y} دقيقة" : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>مسافة جهاز التتبّع المرتبط بهذه الحافلة بالكيلومتر، أو null إن لم يوجد جهاز/قراءة.</summary>
    private async Task<decimal?> DeviceKmAsync(int? busId, CancellationToken ct)
    {
        if (busId is not int id) return null;
        var km = await _db.TrackingDevices.AsNoTracking()
            .Where(d => d.IsActive && d.VehicleId == id && d.MileageM != null && d.MileageM > 0)
            .Select(d => d.MileageM!.Value)
            .FirstOrDefaultAsync(ct);
        return km > 0 ? Math.Round((decimal)(km / 1000.0), 1) : (decimal?)null;
    }

    public async Task<OperationResult> CloseTripAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ChangeTripStatus))
            return OperationResult.Fail("إغلاق الرحلة من صلاحية المالك أو المدير فقط.", "forbidden");
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");
        if (trip.Status == TripStatus.Cancelled) return OperationResult.Fail("الرحلة ملغاة، لا تُغلق.", "cancelled");
        if (trip.Status == TripStatus.Completed) return OperationResult.Fail("الرحلة مغلقة بالفعل.", "already_closed");

        trip.Status = TripStatus.Completed;
        // المسافة الفعلية من مسافة جهاز التتبّع (GPS): قراءة الإغلاق − قراءة الانطلاق. تُترك فارغة إن نقصت إحداهما.
        if (trip.GpsActualKm is null)
        {
            var endKm = await DeviceKmAsync(trip.BusId, ct);
            if (endKm is decimal e && trip.GpsStartKm is decimal st && e >= st)
                trip.GpsActualKm = decimal.Round(e - st, 1);
        }
        _audit.Log(actor, "إغلاق رحلة", "Trip", trip.Id.ToString(),
            $"رحلة {trip.Code}" + (trip.GpsActualKm is decimal g ? $" — المسافة الفعلية {g:0.#} كم (GPS)" : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>إغلاق الرحلة بعد وصولها: تُقفل فلا تُباع كراسي جديدة، وتُسجَّل في التدقيق.</summary>
    /// <summary>تغيير مقعد تذكرة إلى مقعد آخر متاح في نفس الرحلة — كما في القديمة (تغيير المقعد).</summary>
    public async Task<OperationResult> MoveSeatAsync(Actor actor, int ticketId, int newSeat, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.Include(t => t.Trip).FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status != TicketStatus.Issued) return OperationResult.Fail("التذكرة ملغاة — لا يمكن تغيير مقعدها.", "cancelled");
        var trip = ticket.Trip;
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (trip.Status != TripStatus.Scheduled) return OperationResult.Fail("لا يمكن تغيير المقعد بعد انطلاق الرحلة.", "bad_status");
        if (newSeat <= 0 || newSeat > trip.SeatCapacity) return OperationResult.Fail("رقم المقعد خارج سعة الحافلة.", "bad_seat");
        if (newSeat == ticket.SeatNumber) return OperationResult.Fail("التذكرة على هذا المقعد بالفعل.", "same_seat");
        if (await _db.Tickets.AnyAsync(t => t.TripId == trip.Id && t.SeatNumber == newSeat && t.Status == TicketStatus.Issued, ct))
            return OperationResult.Fail("المقعد الجديد محجوز بتذكرة سارية.", "seat_taken");

        var old = ticket.SeatNumber;
        ticket.SeatNumber = newSeat;

        // تخصيص المقعد هو ما ترسمه خريطة المقاعد ويحسبه عدّاد الرحلة: يُفرَّغ القديم ويُشغل الجديد.
        var allocs = await _db.SeatAllocations
            .Where(a => a.TripId == trip.Id && (a.TicketId == ticket.Id || a.SeatNumber == newSeat))
            .ToListAsync(ct);
        foreach (var a in allocs.Where(a => a.TicketId == ticket.Id)) a.SeatNumber = newSeat;
        if (!allocs.Any(a => a.TicketId == ticket.Id))
            _db.SeatAllocations.Add(new SeatAllocation
            {
                TripId = trip.Id, SeatNumber = newSeat, TicketId = ticket.Id, CreatedAtUtc = _clock.UtcNow,
                FromStationId = ticket.BoardStationId, ToStationId = ticket.AlightStationId
            });

        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تغيير مقعد", "Ticket", ticket.Id.ToString(), $"{ticket.PassengerName}: من {old} إلى {newSeat}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>إعادة فتح رحلة مغلقة (بتصحيح من الإدارة).</summary>
    public async Task<OperationResult> ReopenTripAsync(Actor actor, int tripId, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ChangeTripStatus))
            return OperationResult.Fail("إعادة فتح الرحلة من صلاحية المالك أو المدير فقط.", "forbidden");
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult.Fail("هذه الرحلة تخص مكتبًا آخر.", "forbidden");
        var wasCancelled = trip.Status == TripStatus.Cancelled;
        if (trip.Status != TripStatus.Completed && !wasCancelled)
            return OperationResult.Fail("الرحلة ليست مغلقة ولا ملغاة.", "not_closed");

        trip.Status = TripStatus.Scheduled;
        _audit.Log(actor, wasCancelled ? "إرجاع رحلة ملغاة" : "إعادة فتح رحلة", "Trip", trip.Id.ToString(),
            $"رحلة {trip.Code} — السبب: {(string.IsNullOrWhiteSpace(reason) ? "غير مذكور" : reason!.Trim())}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>فتح/إغلاق الحجز العام أونلاين لهذه الرحلة — كما في القديمة (bookToggle).</summary>
    public async Task<OperationResult<bool>> ToggleBookableAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<bool>.Fail("الرحلة غير موجودة.", "not_found");
        if (trip.Status == TripStatus.Cancelled)
            return OperationResult<bool>.Fail("الرحلة ملغاة — لا يمكن فتح الحجز العام.", "cancelled");
        trip.Bookable = !trip.Bookable;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, trip.Bookable ? "فتح الحجز العام" : "إغلاق الحجز العام", "Trip", trip.Id.ToString(), trip.LineName);
        return OperationResult<bool>.Ok(trip.Bookable);
    }

    /// <summary>
    /// حذف الرحلات الملغاة (قرار المالك ٢٦ ديسمبر): تُحذف الرحلة مع حركتها المالية وقيدها في اليومية معًا،
    /// ولا يبقى قيد بلا مستند. يُرفض الحذف إن كان على الرحلة أي تذكرة سارية. سطر تدقيق واحد بالتفاصيل.
    /// </summary>
    public async Task<OperationResult<PurgeResult>> PurgeCancelledAsync(Actor actor, CancellationToken ct = default, IReadOnlyCollection<int>? onlyIds = null)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<PurgeResult>.Fail("حذف الرحلات الملغاة من صلاحية المالك أو المدير فقط.", "forbidden");

        // onlyIds = حذف رحلة فحص واحدة بعينها (فحص ما بعد النشر) بلا شرط الإلغاء؛ وإلا فكل الملغاة.
        var cancelledQuery = onlyIds is { Count: > 0 }
            ? _db.Trips.Where(t => onlyIds.Contains(t.Id))
            : _db.Trips.Where(t => t.Status == TripStatus.Cancelled);
        var cancelled = await cancelledQuery.ToListAsync(ct);
        if (cancelled.Count == 0)
            return OperationResult<PurgeResult>.Ok(new PurgeResult(0, 0, 0, 0m, "", 0m, 0m, 0m, 0m, true));

        var ids = cancelled.Select(t => t.Id).ToList();
        var activeTickets = await _db.Tickets.AsNoTracking()
            .Where(t => ids.Contains(t.TripId) && t.Status != TicketStatus.Cancelled)
            .GroupBy(t => t.TripId).Select(g => new { TripId = g.Key, Count = g.Count() }).ToListAsync(ct);
        var activeMap = activeTickets.ToDictionary(x => x.TripId, x => x.Count);

        // حماية الإيراد (أمر main ٢٨ ديسمبر): لا يُمحى إلا ما لا حركة مالية عليه ولا قيد.
        var blockedMoveIds = await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TripId != null && ids.Contains(m.TripId.Value))
            .Select(m => m.TripId!.Value).Distinct().ToListAsync(ct);
        var blocked = blockedMoveIds.ToHashSet();
        var targets = cancelled
            .Where(t => !blocked.Contains(t.Id))
            .Where(t => !(activeMap.TryGetValue(t.Id, out var n) && n > 0) && actor.CanAccessOffice(t.OfficeId))
            .ToList();
        var skipped = cancelled.Count - targets.Count;
        // حماية الإيراد: منع المحذوف يُسجَّل باسم من حاول وبالأرقام، فلا يمرّ صامتًا.
        var blockedTrips = cancelled.Where(t => blocked.Contains(t.Id)).ToList();
        if (blockedTrips.Count > 0)
        {
            var idsText = string.Join(",", blockedTrips.Select(t => t.Id));
            _audit.Log(actor, "منع حذف رحلة عليها حركة مالية", "Trip", idsText,
                $"رُفض محو {blockedTrips.Count} رحلة عليها حركة مالية أو قيد: " +
                string.Join(" | ", blockedTrips.Select(t => $"{t.Code}")) +
                " — الإلغاء بقيد عكسي هو الطريق، لا المحو.");
            await _db.SaveChangesAsync(ct);   // يُثبت سطر المنع حتى لو لم يبقَ ما يُحذف
        }
        if (targets.Count == 0)
            return OperationResult<PurgeResult>.Ok(new PurgeResult(0, skipped, 0, 0m, "", 0m, 0m, 0m, 0m, true));

        var tIds = targets.Select(t => t.Id).ToList();

        // مجاميع اليومية قبل الحذف
        // الجمع في الذاكرة: SQLite لا يجمع decimal على الخادم، وSQL Server يجمعها، فنوحّد السلوك.
        var debitBefore = (await _db.JournalLines.AsNoTracking().Select(l => l.Debit).ToListAsync(ct)).Sum();
        var creditBefore = (await _db.JournalLines.AsNoTracking().Select(l => l.Credit).ToListAsync(ct)).Sum();

        // الحركات المالية للرحلات وأقيادها
        var moves = await _db.TreasuryTransactions.Where(t => t.TripId != null && tIds.Contains(t.TripId.Value)).ToListAsync(ct);
        var moveIds = moves.Select(m => m.Id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = await _db.JournalEntries.Include(e => e.Lines)
            .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null && moveIds.Contains(e.SourceId!))
            .ToListAsync(ct);
        var amountRemoved = moves.Sum(m => m.Direction == LedgerDirection.In ? m.Amount : -m.Amount);
        var entryNumbers = string.Join(", ", entries.Select(e => string.IsNullOrWhiteSpace(e.Reference) ? "#" + e.Id : e.Reference));

        // تذاكر الرحلات (السارية ممنوعة أصلًا، فالباقي ملغاة) والملحقات
        var tickets = await _db.Tickets.Where(t => tIds.Contains(t.TripId)).ToListAsync(ct);
        var ticketsDeleted = tickets.Count;
        _db.AllowHardDelete = true;   // مسار مأمور من المالك: تصفير رحلات ملغاة (مُدقَّق أدناه)
        _db.JournalLines.RemoveRange(entries.SelectMany(e => e.Lines));
        _db.JournalEntries.RemoveRange(entries);
        _db.TreasuryTransactions.RemoveRange(moves);
        _db.Tickets.RemoveRange(tickets);
        var allocs = await _db.SeatAllocations.Where(a => tIds.Contains(a.TripId)).ToListAsync(ct);
        _db.SeatAllocations.RemoveRange(allocs);
        var locs = await _db.TripLocations.Where(l => tIds.Contains(l.TripId)).ToListAsync(ct);
        _db.TripLocations.RemoveRange(locs);
        var notes = await _db.Notifications.Where(n => n.TripId != null && tIds.Contains(n.TripId.Value)).ToListAsync(ct);
        foreach (var n in notes) n.TripId = null;
        var remits = await _db.EmployeeRemittances.Where(r => tIds.Contains(r.TripId)).ToListAsync(ct);
        foreach (var r in remits) r.TripId = 0;
        _db.Trips.RemoveRange(targets);
        var detail = string.Join(" | ", targets.Select(t =>
            $"رحلة {t.Code} خط {t.LineName} حافلة {t.BusNumber} تاريخ {t.DepartureAtUtc:yyyy-MM-dd}"));
        _audit.Log(actor, "حذف رحلة ملغاة مع حركتها المالية", "Trip", string.Join(",", tIds),
            $"{detail}؛ تذاكر محذوفة: {ticketsDeleted}؛ أُزيل من الخزينة: {amountRemoved:0.##} ج.م؛ قيود محذوفة: {(entries.Count == 0 ? "لا يوجد" : entryNumbers)}");

        try
        {
            // جدول الحجوزات المؤقتة يُنشأ في تهيئة القاعدة الحيّة؛ نتجاوزه بهدوء إن لم يكن موجودًا.
            await _db.Database.ExecuteSqlRawAsync(
                "DELETE FROM TicketHolds WHERE TripId IN (" + string.Join(",", tIds) + ");", ct);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException || ex is Microsoft.Data.SqlClient.SqlException)
        {
        }

        await _db.SaveChangesAsync(ct);

        // مجاميع اليومية بعد الحذف
        var debitAfter = (await _db.JournalLines.AsNoTracking().Select(l => l.Debit).ToListAsync(ct)).Sum();
        var creditAfter = (await _db.JournalLines.AsNoTracking().Select(l => l.Credit).ToListAsync(ct)).Sum();
        var balanced = debitAfter == creditAfter;


        return OperationResult<PurgeResult>.Ok(new PurgeResult(targets.Count, skipped, ticketsDeleted, amountRemoved,
            entryNumbers, debitBefore, creditBefore, debitAfter, creditAfter, balanced));
    }

    public async Task<IReadOnlyList<Trip>> SearchAsync(TripQuery query, Actor actor, CancellationToken ct = default)
    {
        var q = _db.Trips.AsNoTracking().Include(t => t.Office).AsQueryable();

        if (!actor.SeesAllOffices)
        {
            var myOffice = actor.OfficeId ?? 0;
            var key = "\"" + myOffice + "\"";
            q = q.Where(t => t.OfficeId == myOffice
                             || (t.SharedOfficesJson != null && t.SharedOfficesJson.Contains(myOffice.ToString()))
                             || (t.SeatAllocJson != null && t.SeatAllocJson.Contains(key)));
        }
        else if (query.OfficeId is not null) q = q.Where(t => t.OfficeId == query.OfficeId);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            q = q.Where(t => t.LineName.Contains(term) || t.OriginCity.Contains(term)
                             || t.DestinationCity.Contains(term) || t.BusNumber.Contains(term) || t.Code.Contains(term));
        }
        // عيب ١ يناير: فلتر «الصعيد/القاهرة» كان يقرأ مجموعة المكتب فقط، والرحلات تحمل مجموعتها في Trip.Group،
        // فكان الفلتر يعيد صفرًا. الآن: مجموعة الرحلة أولًا، ثم مجموعة مكتبها إن كانت خانة الرحلة فارغة.
        if (!string.IsNullOrWhiteSpace(query.Group))
        {
            var g = query.Group.Trim();
            q = q.Where(t => t.Group == g
                             || ((t.Group == null || t.Group == "")
                                 && t.Office != null && t.Office.Group == g));
        }
        if (query.External == true) q = q.Where(t => t.IsExternal);
        if (query.External == false) q = q.Where(t => !t.IsExternal);
        if (query.Charter == true) q = q.Where(t => t.IsCharter);
        if (query.Charter == false) q = q.Where(t => !t.IsCharter);
        if (query.Status is not null) q = q.Where(t => t.Status == query.Status);
        var take = query.Take is > 0 and <= 500 ? query.Take : 200;

        // تصفية الفترة تُنفَّذ في الذاكرة: تواريخ SQLite نصية، ومقارنتها نصيًا تُظهر رحلة أمس داخل «اليوم والقادمة».
        var rows = await q.OrderBy(t => t.DepartureAtUtc).ThenBy(t => t.Id).Take(take).ToListAsync(ct);
        if (query.FromUtc is not null) rows = rows.Where(t => t.DepartureAtUtc >= query.FromUtc.Value).ToList();
        if (query.ToUtc is not null) rows = rows.Where(t => t.DepartureAtUtc < query.ToUtc.Value).ToList();
        return rows;
    }

    public async Task<TripDetails?> GetDetailsAsync(int tripId, Actor actor, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking()
            .Include(t => t.Office).Include(t => t.Bus).Include(t => t.Driver)
            .FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return null;
        if (!actor.CanAccessOffice(trip.OfficeId)) return null;
        // قاعدة المالك: المشرف يرى رحلته المسندة إليه فقط — الربط صار ممكنًا من شاشة المستخدمين (سجل المشرف).
        if (actor.Role == Role.Supervisor && await SupervisorLinkedAsync(actor, ct)
            && !await SupervisorOwnsAsync(actor, trip.SupervisorId, ct)) return null;

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId)
            .OrderBy(t => t.SeatNumber)
            .ToListAsync(ct);

        var allocations = await _db.SeatAllocations.AsNoTracking()
            .Where(a => a.TripId == tripId)
            .ToListAsync(ct);

        // الكرسي الواحد قد يحمل أكثر من تخصيص بعد أجزاء الخط (جزءان لا يتقاطعان) — تجميع لا قاموس.
        var bySeat = allocations.GroupBy(a => a.SeatNumber).ToDictionary(g => g.Key, g => g.ToList());
        var ticketById = tickets.ToDictionary(t => t.Id);
        // أسماء المحطات لوصف الجزء المباع على الكرسي.
        var stationNames = await _db.Stations.AsNoTracking()
            .Select(st => new { st.Id, st.Name }).ToListAsync(ct);
        var stationName = stationNames.ToDictionary(st => st.Id, st => st.Name);

        var seats = new List<SeatInfo>(trip.SeatCapacity);
        for (var n = 1; n <= trip.SeatCapacity; n++)
        {
            if (!bySeat.TryGetValue(n, out var list) || list.Count == 0)
            {
                seats.Add(new SeatInfo(n, false, null, null));
                continue;
            }
            var first = list[0];
            var name = ticketById.TryGetValue(first.TicketId, out var tk) ? tk.PassengerName : null;
            var segment = SegmentLabel(list, stationName);
            seats.Add(new SeatInfo(n, true, name, first.TicketId, segment));
        }

        var issued = tickets.Where(t => t.Status == TicketStatus.Issued).ToList();
        // إيراد الشحن على الرحلة (أمر المالك ٣٠ ديسمبر): يُحسب على التعريفة إن سُجّلت وإلا المبلغ المسجَّل،
        // ويُستثنى ما أُبطل من البوليصات.
        var tripShipments = await _db.Shipments.AsNoTracking()
            .Where(s => s.TripId == tripId && s.VoidedAtUtc == null)
            .Select(s => new { s.Fare, s.Amount })
            .ToListAsync(ct);
        var shipmentRevenue = tripShipments.Sum(s => s.Fare ?? s.Amount);
        return new TripDetails
        {
            Trip = trip,
            Seats = seats,
            Tickets = tickets,
            SoldCount = issued.Count,
            AvailableSeats = trip.SeatCapacity - allocations.Count,
            Revenue = issued.Sum(t => t.Price),
            ShipmentRevenue = decimal.Round(shipmentRevenue, 2),
            ShipmentCount = tripShipments.Count
        };
    }

    /// <summary>
    /// وصف الجزء المباع على الكرسي (أمر المالك ٣٠ ديسمبر): «القاهرة←طهطا»، و«جزءان» إن بيع على جزأين.
    /// الخط كله لا يُوصف — يظهر «محجوز» كما قبل اليوم.
    /// </summary>
    private static string? SegmentLabel(IReadOnlyList<CodeBus.Core.Domain.SeatAllocation> list,
        IReadOnlyDictionary<int, string> names)
    {
        var partial = list.Where(a => a.FromStationId is not null && a.ToStationId is not null).ToList();
        if (partial.Count == 0) return null;
        string Name(int? id) => id is int v && names.TryGetValue(v, out var s) ? s : "—";
        if (partial.Count > 1)
            return string.Join(" · ", partial.Select(a => $"{Name(a.FromStationId)}←{Name(a.ToStationId)}"));
        var one = partial[0];
        return $"{Name(one.FromStationId)}←{Name(one.ToStationId)}";
    }

    public async Task<IReadOnlyList<Trip>> UpcomingAsync(int take, Actor actor, CancellationToken ct = default)
    {
        var q = _db.Trips.AsNoTracking().Include(t => t.Office)
            .Where(t => t.Status == TripStatus.Scheduled && t.DepartureAtUtc >= _clock.UtcNow.AddHours(-2));
        if (!actor.SeesAllOffices) q = q.Where(t => t.OfficeId == actor.OfficeId);
        return await q.OrderBy(t => t.DepartureAtUtc).Take(take).ToListAsync(ct);
    }

    public async Task<Dictionary<int, int>> SoldCountsAsync(IEnumerable<int> tripIds, CancellationToken ct = default)
    {
        var ids = tripIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<int, int>();
        var rows = await _db.SeatAllocations.AsNoTracking()
            .Where(a => ids.Contains(a.TripId))
            .GroupBy(a => a.TripId)
            .Select(g => new { TripId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.TripId, r => r.Count);
    }

    /// <summary>ركاب الرحلة لرسالة جماعية أو كشف ركاب: التذاكر السارية فقط، مرتبة بالمقعد، ومقيدة بمكتب المستخدم.</summary>
    public async Task<OperationResult<IReadOnlyList<Ticket>>> PassengerListAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult<IReadOnlyList<Ticket>>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult<IReadOnlyList<Ticket>>.Fail("هذه الرحلة تتبع مكتبًا آخر.", "forbidden");

        var rows = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.Status == TicketStatus.Issued)
            .OrderBy(t => t.SeatNumber)
            .ToListAsync(ct);
        return OperationResult<IReadOnlyList<Ticket>>.Ok(rows);
    }

    /// <summary>تكاليف الرحلة: أجور + وقود + مصروفات، والإيراد المحصّل بعد الإلغاءات، والصافي.</summary>
    public async Task<TripCosts> CostsAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct)
                   ?? throw new InvalidOperationException("الرحلة غير موجودة.");
        if (!actor.CanAccessOffice(trip.OfficeId)) throw new InvalidOperationException("هذه الرحلة تتبع مكتبًا آخر.");

        var tickets = await _db.Tickets.AsNoTracking().Where(t => t.TripId == tripId).ToListAsync(ct);
        var issued = tickets.Where(t => t.Status == TicketStatus.Issued).ToList();
        var cancelled = tickets.Where(t => t.Status != TicketStatus.Issued).ToList();

        var fuel = await _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null).Where(f => f.TripId == tripId).ToListAsync(ct);
        var expenses = await _db.Expenses.AsNoTracking().Where(e => e.TripId == tripId).ToListAsync(ct);

        var revenue = issued.Sum(t => t.PaidAmount);
        // إيراد الشحن يدخل مكسب الرحلة (أمر المالك ٣٠ ديسمبر): يُحسب على التعريفة إن سُجّلت وإلا المبلغ،
        // والمُبطل من البوليصات لا يُحتسب. يظهر سطرًا منفصلًا حتى يُعرف كم منه شحن وكم تذاكر.
        var tripShipments = await _db.Shipments.AsNoTracking()
            .Where(sh => sh.TripId == tripId && sh.VoidedAtUtc == null)
            .Select(sh => new { sh.Fare, sh.Amount })
            .ToListAsync(ct);
        var shipmentRevenue = decimal.Round(tripShipments.Sum(sh => sh.Fare ?? sh.Amount), 2);
        var fuelCost = fuel.Sum(f => f.Cost);
        var otherCost = expenses.Sum(e => e.Amount);
        var wages = trip.DriverPay + trip.SupervisorPay;

        // التكلفة الفعلية للرحلة الخارجية (طلب المالك ٢٦ ديسمبر):
        // الاستهلاك يُجلب من آخر تعبئتين للعداد إن أمكن، وإلا من الخانة اليدوية المحفوظة.
        decimal autoConsumption = 0m;
        var consumptionAuto = false;
        decimal? lastLitrePrice = null;
        if (trip.BusId is not null)
        {
            var fills = await _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null)
                .Where(f => f.BusId == trip.BusId)
                .OrderByDescending(f => f.Date).ThenByDescending(f => f.Id)
                .Take(200).ToListAsync(ct);
            if (fills.Count > 0) lastLitrePrice = fills[0].PricePerLitre;
            // نفس حساب شاشة الأسطول (FuelEfficiency) حتى لا يختلف الرقم بين الشاشتين.
            var eff = FuelEfficiency.Compute(fills, _ => "bus").FirstOrDefault();
            if (eff is not null)
            {
                autoConsumption = eff.Per100;
                consumptionAuto = true;
            }
        }
        var distanceKm = trip.ExtDistanceKm ?? 0m;
        var consumption = trip.ExtConsumptionL100 ?? (consumptionAuto ? autoConsumption : 0m);
        // أمر المالك ٢٦ ديسمبر: آخر تعبئة إن وُجدت، وإلا السعر الافتراضي ٢٢٫٥ ج.م — وكلاهما قابل للتعديل.
        var dieselPrice = trip.ExtDieselPrice ?? lastLitrePrice ?? DefaultDieselPrice;
        var fuelEstimate = decimal.Round(distanceKm * consumption / 100m * dieselPrice, 2);
        var tip = trip.ExtTip ?? 0m;
        var cards = trip.ExtCards ?? 0m;
        // لا ازدواج: إن كانت هناك تعبئات مسجَّلة على الرحلة فهي الوقود الفعلي، والتقدير يظهر للمقارنة فقط.
        var fuelInTotal = fuelCost > 0 ? fuelCost : fuelEstimate;
        // عمولة الوكيل جزء من التكلفة الفعلية للرحلة الخارجية (طلب المالك ٢٧ ديسمبر).
        var agentCommission = trip.ExtAgentCommission ?? 0m;
        // المبيت ورسوم الطريق وأجر الانتظار تدخل التكلفة الفعلية (طلب المالك ٢٧ ديسمبر).
        // طلب المالك ٢٧ ديسمبر (دفعة ثالثة): البدل عن كل ليلة، فيُضرب في عدد ليالي المبيت (بحد أدنى ليلة واحدة).
        var stayNights = Math.Max(1, trip.ExtStayNights ?? 1);
        var lodging = ((trip.ExtDriverLodging ?? 0m) + (trip.ExtSupervisorLodging ?? 0m)) * stayNights;
        var roadFees = (trip.ExtParking ?? 0m) + (trip.ExtGates ?? 0m) + (trip.ExtPermits ?? 0m);
        var waitPay = (trip.ExtWaitHours ?? 0m) * (trip.ExtWaitRate ?? 0m);
        // مصروفات أخرى مُدخلة يدويًا على الرحلة الخارجية تُضاف للتكلفة (طلب المالك ٢٧ ديسمبر).
        otherCost += trip.ExtOtherCost ?? 0m;
        var total = wages + fuelInTotal + tip + cards + otherCost + agentCommission + lodging + roadFees + waitPay;
        var costPerKm = distanceKm > 0 ? decimal.Round(total / distanceKm, 2) : 0m;

        // اقتراح سعر البيع: التكلفة الفعلية + هامش ربح قابل للتعديل، ويُقرَّب لأعلى إلى أقرب ٥٠ ج.م.
        var margin = trip.ExtMarginPercent ?? DefaultMarginPercent;
        var rawSuggested = total * (1m + margin / 100m);
        var suggestedPrice = rawSuggested <= 0m ? 0m : Math.Ceiling(rawSuggested / 50m) * 50m;
        var salePrice = trip.ExtSalePrice ?? suggestedPrice;
        // الرحلة الخارجية بسعر رحلة كاملة: الإيراد هو سعر البيع، لا تحصيل تذاكر.
        if (trip.IsExternal) revenue = salePrice;
        // الشحن إيراد إضافي فوق التذاكر أو فوق سعر بيع الرحلة الخارجية.
        revenue += shipmentRevenue;

        return new TripCosts(
            DriverPay: trip.DriverPay,
            SupervisorPay: trip.SupervisorPay,
            FuelCost: fuelCost,
            OtherCost: otherCost,
            ExpenseCount: expenses.Count,
            ExpenseNames: string.Join("، ", expenses.Select(e => e.Category + " " + Fmt.Money(e.Amount))),
            TotalCost: total,
            Revenue: revenue,
            Net: revenue - total,
            CancelledCount: cancelled.Count,
            Refunds: cancelled.Sum(t => t.PaidAmount),
            DistanceKm: distanceKm,
            ConsumptionL100: consumption,
            ConsumptionAuto: consumptionAuto,
            DieselPrice: dieselPrice,
            FuelEstimate: fuelEstimate,
            Tip: tip,
            Cards: cards,
            CostPerKm: costPerKm,
            FuelFromFills: fuelCost > 0,
            AgentCommission: agentCommission,
            MarginPercent: margin,
            SuggestedPrice: suggestedPrice,
            SalePrice: salePrice,
            ExpectedProfit: salePrice - total,
            RoundTrip: trip.ExtRoundTrip,
            Lodging: lodging,
            RoadFees: roadFees,
            WaitPay: waitPay,
            Deposit: trip.ExtDeposit ?? 0m,
            Remaining: Math.Max(0m, salePrice - (trip.ExtDeposit ?? 0m)),
            ClientName: trip.ExtClientName,
            ClientPhone: trip.ExtClientPhone,
            ContractNo: trip.ExtContractNo,
            StayNights: trip.ExtStayNights ?? 0) with
        {
            ShipmentRevenue = shipmentRevenue,
            ShipmentCount = tripShipments.Count
        };

    }

    /// <summary>حساب الموظفين في الرحلة: المستحق على كل موظف، وما حصّله، وما سلّمه للمكتب، والرصيد عليه — بالأدوار بلا أسماء.</summary>
    public async Task<IReadOnlyList<TripStaffLine>> StaffAccountAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null || !actor.CanAccessOffice(trip.OfficeId)) return Array.Empty<TripStaffLine>();

        var rows = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.Status == TicketStatus.Issued)
            .ToListAsync(ct);
        if (rows.Count == 0) return Array.Empty<TripStaffLine>();

        var userIds = rows.Select(t => t.IssuedByUserId).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToListAsync(ct);
        var remits = await _db.EmployeeRemittances.AsNoTracking()
            .Where(r => r.TripId == tripId && userIds.Contains(r.UserId))
            .ToListAsync(ct);

        return rows.GroupBy(t => t.IssuedByUserId)
            .Select(g =>
            {
                var user = users.FirstOrDefault(u => u.Id == g.Key);
                var due = g.Sum(t => t.Price);
                var paid = g.Sum(t => t.PaidAmount);
                var handed = remits.Where(r => r.UserId == g.Key).Sum(r => r.Amount);
                return new TripStaffLine(
                    Role: user?.Role.Ar() ?? "—",
                    Tickets: g.Count(),
                    Due: due,
                    Collected: paid,
                    Handed: handed,
                    Balance: due - handed,
                    NotCollected: due - paid,
                    UserId: g.Key);
            })
            .OrderByDescending(x => x.Due)
            .ToList();
    }

    /// <summary>
    /// تحصيل من موظف: يُقيَّد في الخزينة «داخل» بوسم «تحصيل من موظف»، ويُخصم من المستحق عليه.
    /// لا يقبل مبلغًا أكبر من المستحق على الموظف في هذه الرحلة، ولا مبلغًا صفرًا.
    /// </summary>
    public async Task<OperationResult<EmployeeRemittance>> RemitAsync(Actor actor, RemitRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<EmployeeRemittance>.Fail("التحصيل من الموظفين من صلاحية المالك أو المحاسب.", "forbidden");

        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.TripId, ct);
        if (trip is null) return OperationResult<EmployeeRemittance>.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult<EmployeeRemittance>.Fail("هذه الرحلة تتبع مكتبًا آخر.", "forbidden");

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return OperationResult<EmployeeRemittance>.Fail("الموظف غير موجود.", "not_found");

        var staff = await StaffAccountAsync(actor, request.TripId, ct);
        var line = staff.FirstOrDefault(x => x.UserId == request.UserId);
        if (line is null) return OperationResult<EmployeeRemittance>.Fail("لا تذاكر لهذا الموظف في هذه الرحلة.", "no_tickets");

        // ثلاث خانات لكل طريقة (طلب المالك ٢٤ ديسمبر): إن أُرسلت الخانات فهي المبلغ، وإلا المبلغ المفرد.
        var split = request.Cash + request.Wallet + request.Insta;
        if (split < 0 || request.Cash < 0 || request.Wallet < 0 || request.Insta < 0)
            return OperationResult<EmployeeRemittance>.Fail("لا مبالغ سالبة.", "invalid_amount");
        var amount = decimal.Round(split > 0 ? split : request.Amount, 2);
        if (amount <= 0) return OperationResult<EmployeeRemittance>.Fail("أدخل مبلغًا في خانة واحدة على الأقل.", "invalid_amount");
        var kind = request.Kind == "ship" ? "ship" : "t";
        if (kind == "t" && amount > line.Balance)
            return OperationResult<EmployeeRemittance>.Fail($"المتبقي على الموظف {Fmt.Money(line.Balance)} فقط.", "overpaid");

        // الخزنة المختارة إلزامية: يُقيَّد التحصيل عليها لا على مكتب الرحلة.
        // الخزنة: إما خزنة داخل مكتب (CashBoxId) أو خزنة المكتب نفسها (CashOfficeId) — كلاهما مسموح.
        Office? cashOffice = null;
        CashBox? cashBox = null;
        if (request.CashBoxId is int boxId && boxId > 0)
        {
            cashBox = await _db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(b => b.Id == boxId, ct);
            if (cashBox is null || !cashBox.IsActive)
                return OperationResult<EmployeeRemittance>.Fail("الخزنة المختارة غير متاحة.", "bad_cash_office");
            cashOffice = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == cashBox.OfficeId, ct);
            if (cashOffice is null || !cashOffice.IsActive)
                return OperationResult<EmployeeRemittance>.Fail("الخزنة المختارة غير متاحة.", "bad_cash_office");
        }
        else
        {
            if (request.CashOfficeId <= 0)
                return OperationResult<EmployeeRemittance>.Fail("اختر الخزنة التي يدخلها المال.", "no_cash_office");
            cashOffice = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == request.CashOfficeId, ct);
            if (cashOffice is null || !cashOffice.IsActive)
                return OperationResult<EmployeeRemittance>.Fail("الخزنة المختارة غير متاحة.", "bad_cash_office");
        }
        if (!actor.CanAccessOffice(cashOffice.Id))
            return OperationResult<EmployeeRemittance>.Fail("الخزنة المختارة تتبع مكتبًا آخر.", "forbidden_office");

        var now = _clock.UtcNow;
        var reference = $"RM-{trip.Id}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var parts = split > 0
            ? new List<(decimal Value, string Method, string Label)>
              {
                  (decimal.Round(request.Cash, 2), "cash", "نقدي"),
                  (decimal.Round(request.Wallet, 2), "wallet", "محفظة إلكترونية"),
                  (decimal.Round(request.Insta, 2), "insta", "إنستاباي")
              }.Where(x => x.Value > 0).ToList()
            : new List<(decimal Value, string Method, string Label)>
              {
                  (amount, (request.Method ?? "نقدي") switch { "محفظة" => "wallet", "إنستاباي" => "insta", _ => "cash" }, request.Method ?? "نقدي")
              };
        TreasuryTransaction? movement = null;
        foreach (var part in parts)
        {
            var partRow = new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = LedgerDirection.In,
                Amount = part.Value,
                Method = part.Method,
                Category = "تحصيل من موظف",
                Description = $"{line.Role} · {trip.LineName} · {(kind == "ship" ? "مبالغ شحن" : "تذاكر")} · {part.Label}" + (cashBox is null ? "" : $" · {cashBox.Name}"),
                TripId = trip.Id,
                UserId = actor.UserId,
                ReferenceNumber = reference,
                OfficeId = cashOffice.Id,
                CashBoxId = cashBox?.Id
            };
            _db.TreasuryTransactions.Add(partRow);
            movement ??= partRow;
        }
        await _db.SaveChangesAsync(ct);
        var methodText = string.Join(" + ", parts.Select(p => $"{Fmt.Money(p.Value)} {p.Label}"));

        var row = new EmployeeRemittance
        {
            TripId = trip.Id,
            OfficeId = cashOffice.Id,
            UserId = request.UserId,
            Amount = amount,
            Method = methodText,
            Kind = kind,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note!.Trim(),
            CreatedAtUtc = now,
            CreatedByUserId = actor.UserId,
            TreasuryTransactionId = movement!.Id
        };
        _db.EmployeeRemittances.Add(row);
        _audit.Log(actor, "تحصيل من موظف", "EmployeeRemittance", trip.Id.ToString(),
            $"{line.Role} · {methodText} · {(kind == "ship" ? "شحن" : "تذاكر")} · الخزنة: {cashOffice.Name}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeRemittance>.Ok(row);
    }

    /// <summary>الموظفون الذين لهم تذاكر في الرحلة (لنموذج التحصيل) — بالأدوار بلا أسماء.</summary>
    public async Task<IReadOnlyList<TripStaffLine>> StaffChoicesAsync(Actor actor, int tripId, CancellationToken ct = default)
        => await StaffAccountAsync(actor, tripId, ct);

    /// <summary>حفظ أجور الرحلة (سائق ومشرف) — من صلاحية المالك أو المحاسب.</summary>
    public async Task<OperationResult> SaveCostsAsync(Actor actor, int tripId, decimal driverPay, decimal supervisorPay, CancellationToken ct = default,
        decimal? extDistanceKm = null, decimal? extConsumption = null, decimal? extDieselPrice = null, decimal? extTip = null, decimal? extCards = null,
        decimal? extAgentCommission = null, decimal? extMarginPercent = null, decimal? extSalePrice = null, bool? extRoundTrip = null,
        decimal? extDriverLodging = null, decimal? extSupervisorLodging = null, decimal? extParking = null,
        decimal? extGates = null, decimal? extPermits = null, decimal? extWaitHours = null, decimal? extWaitRate = null,
        int? extStayNights = null, string? extClientName = null, string? extClientPhone = null,
        string? extContractNo = null, decimal? extDeposit = null, decimal? extOtherCost = null,
        DateTime? extDepartedActual = null, DateTime? extReturnedActual = null)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("تكاليف الرحلة من صلاحية المالك أو المحاسب.", "forbidden");
        if (driverPay < 0 || supervisorPay < 0)
            return OperationResult.Fail("لا أجور سالبة.", "invalid_amount");
        if ((extDistanceKm ?? 0) < 0 || (extConsumption ?? 0) < 0 || (extDieselPrice ?? 0) < 0 || (extTip ?? 0) < 0 || (extCards ?? 0) < 0)
            return OperationResult.Fail("لا قيم سالبة في تكلفة الرحلة.", "invalid_amount");
        if ((extAgentCommission ?? 0) < 0 || (extSalePrice ?? 0) < 0)
            return OperationResult.Fail("لا عمولة وكيل ولا سعر بيع سالب.", "invalid_amount");
        if ((extMarginPercent ?? 0) < 0 || (extMarginPercent ?? 0) > 300)
            return OperationResult.Fail("هامش الربح بين ٠٪ و٣٠٠٪.", "invalid_amount");
        if ((extDriverLodging ?? 0) < 0 || (extSupervisorLodging ?? 0) < 0 || (extParking ?? 0) < 0
            || (extGates ?? 0) < 0 || (extPermits ?? 0) < 0 || (extWaitHours ?? 0) < 0 || (extWaitRate ?? 0) < 0 || (extDeposit ?? 0) < 0)
            return OperationResult.Fail("لا قيم سالبة في المبيت أو رسوم الطريق أو الانتظار أو العربون.", "invalid_amount");
        if ((extStayNights ?? 0) < 0 || (extStayNights ?? 0) > 60)
            return OperationResult.Fail("عدد ليالي المبيت بين ٠ و٦٠.", "invalid_amount");

        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult.Fail("هذه الرحلة تتبع مكتبًا آخر.", "forbidden");

        var oldDriver = trip.DriverPay;
        var oldSupervisor = trip.SupervisorPay;
        trip.DriverPay = decimal.Round(driverPay, 2);
        trip.SupervisorPay = decimal.Round(supervisorPay, 2);
        // التكلفة الفعلية للرحلة الخارجية: تُحفظ كما أدخلها المستخدم (الفارغ يبقى فارغًا ليُحسب تلقائيًا).
        trip.ExtDistanceKm = extDistanceKm is null ? trip.ExtDistanceKm : decimal.Round(extDistanceKm.Value, 2);
        trip.ExtConsumptionL100 = extConsumption is null ? trip.ExtConsumptionL100 : decimal.Round(extConsumption.Value, 2);
        trip.ExtDieselPrice = extDieselPrice is null ? trip.ExtDieselPrice : decimal.Round(extDieselPrice.Value, 2);
        trip.ExtTip = extTip is null ? trip.ExtTip : decimal.Round(extTip.Value, 2);
        trip.ExtCards = extCards is null ? trip.ExtCards : decimal.Round(extCards.Value, 2);
        // طلب المالك ٢٧ ديسمبر: عمولة وكيل وهامش ربح وسعر بيع الرحلة كاملة، وذهاب/عودة.
        trip.ExtAgentCommission = extAgentCommission is null ? trip.ExtAgentCommission : decimal.Round(extAgentCommission.Value, 2);
        trip.ExtOtherCost = extOtherCost is null ? trip.ExtOtherCost : decimal.Round(extOtherCost.Value, 2);
        trip.ExtMarginPercent = extMarginPercent is null ? trip.ExtMarginPercent : decimal.Round(extMarginPercent.Value, 2);
        trip.ExtSalePrice = extSalePrice is null ? trip.ExtSalePrice : decimal.Round(extSalePrice.Value, 2);
        if (extRoundTrip is bool rt) trip.ExtRoundTrip = rt;
        // الدفعة الثانية (٢٧ ديسمبر): الجهة المتعاقدة والعربون والمبيت ورسوم الطريق والانتظار.
        trip.ExtDriverLodging = extDriverLodging is null ? trip.ExtDriverLodging : decimal.Round(extDriverLodging.Value, 2);
        trip.ExtSupervisorLodging = extSupervisorLodging is null ? trip.ExtSupervisorLodging : decimal.Round(extSupervisorLodging.Value, 2);
        trip.ExtParking = extParking is null ? trip.ExtParking : decimal.Round(extParking.Value, 2);
        trip.ExtGates = extGates is null ? trip.ExtGates : decimal.Round(extGates.Value, 2);
        trip.ExtPermits = extPermits is null ? trip.ExtPermits : decimal.Round(extPermits.Value, 2);
        trip.ExtWaitHours = extWaitHours is null ? trip.ExtWaitHours : decimal.Round(extWaitHours.Value, 2);
        trip.ExtWaitRate = extWaitRate is null ? trip.ExtWaitRate : decimal.Round(extWaitRate.Value, 2);
        if (extStayNights is int nights) trip.ExtStayNights = nights;
        if (extClientName is not null) trip.ExtClientName = string.IsNullOrWhiteSpace(extClientName) ? null : extClientName.Trim();
        if (extClientPhone is not null) trip.ExtClientPhone = string.IsNullOrWhiteSpace(extClientPhone) ? null : extClientPhone.Trim();
        if (extContractNo is not null) trip.ExtContractNo = string.IsNullOrWhiteSpace(extContractNo) ? null : extContractNo.Trim();
        trip.ExtDeposit = extDeposit is null ? trip.ExtDeposit : decimal.Round(extDeposit.Value, 2);
        // طلب المالك ٢٧ ديسمبر (دفعة ثالثة): وقت الإقلاع والعودة كما حدثا، يُسجَّلان يدويًا ويظهران في تقرير الربحية.
        if (extDepartedActual is DateTime departedActual) trip.ExtDepartedActualUtc = Fmt.FromCairo(departedActual);
        if (extReturnedActual is DateTime returnedActual) trip.ExtReturnedActualUtc = Fmt.FromCairo(returnedActual);

        _audit.Log(actor, "تعديل تكاليف رحلة", "Trip", trip.Id.ToString(),
            $"أجر السائق {Fmt.Money(oldDriver)} ← {Fmt.Money(trip.DriverPay)} · بدل المشرف {Fmt.Money(oldSupervisor)} ← {Fmt.Money(trip.SupervisorPay)}"
            + (trip.IsExternal
                ? $" · مسافة {Fmt.Money(trip.ExtDistanceKm ?? 0)} كم · استهلاك {Fmt.Money(trip.ExtConsumptionL100 ?? 0)} لتر/١٠٠كم · سعر اللتر {Fmt.Money(trip.ExtDieselPrice ?? 0)} · إكرامية {Fmt.Money(trip.ExtTip ?? 0)} · كارتات {Fmt.Money(trip.ExtCards ?? 0)}"
                : string.Empty));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>هل حساب هذا المشرف مربوط بسجل مشرف؟ إن لم يكن مربوطًا نحفظ السلوك القديم (مجموعته) حتى لا يتعطّل في العمل.</summary>
    private async Task<bool> SupervisorLinkedAsync(Actor actor, CancellationToken ct)
        => await _db.Supervisors.AsNoTracking().AnyAsync(x => x.UserId == actor.UserId, ct);

    /// <summary>هل هذه الرحلة مسندة إلى سجل المشرف المرتبط بحساب هذا المستخدم؟</summary>
    private async Task<bool> SupervisorOwnsAsync(Actor actor, int? tripSupervisorId, CancellationToken ct)
    {
        if (tripSupervisorId is null) return false;
        var myIds = await _db.Supervisors.AsNoTracking()
            .Where(x => x.UserId == actor.UserId).Select(x => x.Id).ToListAsync(ct);
        return myIds.Contains(tripSupervisorId.Value);
    }
}

    /// <summary>ملخص تكاليف رحلة كما تعرضه شاشة الرحلة.</summary>
public sealed record TripCosts(decimal DriverPay, decimal SupervisorPay, decimal FuelCost, decimal OtherCost, int ExpenseCount,
    string ExpenseNames, decimal TotalCost, decimal Revenue, decimal Net, int CancelledCount, decimal Refunds,
    decimal DistanceKm = 0m, decimal ConsumptionL100 = 0m, bool ConsumptionAuto = false, decimal DieselPrice = 0m,
    decimal FuelEstimate = 0m, decimal Tip = 0m, decimal Cards = 0m, decimal CostPerKm = 0m, bool FuelFromFills = false,
    decimal AgentCommission = 0m, decimal MarginPercent = 0m, decimal SuggestedPrice = 0m, decimal SalePrice = 0m,
    decimal ExpectedProfit = 0m, bool RoundTrip = false,
    decimal Lodging = 0m, decimal RoadFees = 0m, decimal WaitPay = 0m, decimal Deposit = 0m, decimal Remaining = 0m,
    string? ClientName = null, string? ClientPhone = null, string? ContractNo = null, int StayNights = 0)
{
    /// <summary>إيراد شحنات الرحلة — داخل الإيراد والصافي، ويُعرض سطرًا منفصلًا (أمر المالك ٣٠ ديسمبر).</summary>
    public decimal ShipmentRevenue { get; init; }

    /// <summary>عدد شحنات الرحلة.</summary>
    public int ShipmentCount { get; init; }

    /// <summary>إيراد التذاكر وحده = الإيراد ناقص الشحن.</summary>
    public decimal TicketRevenue => decimal.Round(Revenue - ShipmentRevenue, 2);
}

/// <summary>سطر حساب موظف في رحلة: دوره فقط، والمستحق والمحصَّل والمسلَّم للمكتب والرصيد عليه.</summary>
public sealed record TripStaffLine(string Role, int Tickets, decimal Due, decimal Collected, decimal Handed, decimal Balance, decimal NotCollected, int UserId)
{
    public decimal Remaining => Balance;


}

/// <summary>نتيجة حذف الرحلات الملغاة مع حركاتها المالية: ما حُذف وما أُزيل من الخزينة وحالة توازن القيود بعده.</summary>
public sealed record PurgeResult(int Deleted, int Skipped, int TicketsDeleted, decimal AmountRemoved, string EntryNumbers,
    decimal DebitBefore, decimal CreditBefore, decimal DebitAfter, decimal CreditAfter, bool Balanced);

/// <summary>سطر «راكب متأثر بتغيير موعد الرحلة» — البند ٦.</summary>
public sealed record ScheduleAffectedRow(int TicketId, string TicketNumber, string PassengerName, string? PassengerPhone,
    int SeatNumber, DateTime? PreviousDepartureUtc, DateTime? ChangedAtUtc, string? ChangedBy);
