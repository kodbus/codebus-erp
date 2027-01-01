using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>الحافلات والسائقون: كيانات مستقلة تُربط بالرحلات، ولا تُحجز مرتين في وقت واحد.</summary>
public class FleetService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public FleetService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public async Task<IReadOnlyList<Bus>> ListBusesAsync(Actor actor, int? officeId = null, CancellationToken ct = default)
    {
        var q = _db.Buses.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(b => b.OfficeId == actor.OfficeId);
        else if (officeId is not null) q = q.Where(b => b.OfficeId == officeId);
        return await q.OrderBy(b => b.Number).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Driver>> ListDriversAsync(Actor actor, int? officeId = null, CancellationToken ct = default)
    {
        // أمر المالك ٢٩ ديسمبر (300921955): السائق المعطّل (له سجلات قديمة) يُخفى من القوائم ولا يُمحى.
        var q = _db.Drivers.AsNoTracking().Where(d => d.IsActive).AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(d => d.OfficeId == actor.OfficeId);
        else if (officeId is not null) q = q.Where(d => d.OfficeId == officeId);
        return await q.OrderBy(d => d.FullName).ToListAsync(ct);
    }

    public async Task<OperationResult<Bus>> CreateBusAsync(Actor actor, CreateBusRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Bus>.Fail("إدارة الحافلات من صلاحية المالك أو المدير فقط.", "forbidden");

        var number = (request.Number ?? string.Empty).Trim();
        var type = (request.BusType ?? string.Empty).Trim();
        if (number.Length < 1) return OperationResult<Bus>.Fail("رقم الحافلة مطلوب.", "invalid_number");
        if (request.SeatCapacity is < 1 or > 80) return OperationResult<Bus>.Fail("عدد الكراسي يجب أن يكون بين ١ و ٨٠.", "invalid_capacity");
        if (type.Length < 2) return OperationResult<Bus>.Fail("نوع الحافلة مطلوب.", "invalid_type");
        if (await _db.Buses.AnyAsync(b => b.Number == number, ct))
            return OperationResult<Bus>.Fail("رقم الحافلة مستخدم بالفعل.", "duplicate_number");

        if (!TryDate(request.LicenceExpiry, out var lic)) return OperationResult<Bus>.Fail("تاريخ انتهاء الرخصة غير صحيح (يوم/شهر/سنة).", "invalid_date");
        if (!TryDate(request.InsuranceExpiry, out var ins)) return OperationResult<Bus>.Fail("تاريخ انتهاء التأمين غير صحيح (يوم/شهر/سنة).", "invalid_date");

        var officeResult = await ResolveOfficeAsync(actor, request.OfficeId, ct);
        if (!officeResult.Succeeded || officeResult.Value is null)
            return OperationResult<Bus>.Fail(officeResult.Error, officeResult.Code);

        var bus = new Bus
        {
            Number = number,
            SeatCapacity = request.SeatCapacity,
            BusType = type,
            OfficeId = officeResult.Value.Id,
            IsActive = true,
            CreatedAtUtc = _clock.UtcNow,
            OdometerKm = request.OdometerKm,
            KmLastMaintenance = request.KmLastMaintenance,
            PlateNumber = string.IsNullOrWhiteSpace(request.PlateNumber) ? null : request.PlateNumber!.Trim(),
            CostCenter = string.IsNullOrWhiteSpace(request.CostCenter) ? null : request.CostCenter!.Trim(),
            TrackingProviderId = string.IsNullOrWhiteSpace(request.TrackingProviderId) ? null : request.TrackingProviderId!.Trim(),
            PetroappBusId = string.IsNullOrWhiteSpace(request.PetroappBusId) ? null : request.PetroappBusId!.Trim(),
            Model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model!.Trim(),
            LicenceExpiry = lic,
            InsuranceExpiry = ins,
            TrackingProvider = string.IsNullOrWhiteSpace(request.TrackingProvider) ? null : request.TrackingProvider!.Trim()
        };
        if (bus.TrackingProviderId is not null) { bus.TrackingLinkedAtUtc = _clock.UtcNow; }
        _db.Buses.Add(bus);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة حافلة", "Bus", bus.Id.ToString(), $"حافلة {bus.Number} - {bus.BusType} - {bus.SeatCapacity} كرسيًا");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Bus>.Ok(bus);
    }

    public async Task<OperationResult<Driver>> CreateDriverAsync(Actor actor, CreateDriverRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Driver>.Fail("إدارة السائقين من صلاحية المالك أو المدير فقط.", "forbidden");

        var name = (request.FullName ?? string.Empty).Trim();
        var phone = (request.Phone ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult<Driver>.Fail("اسم السائق مطلوب.", "invalid_name");
        if (phone.Length < 7) return OperationResult<Driver>.Fail("رقم هاتف السائق مطلوب.", "invalid_phone");

        var officeResult = await ResolveOfficeAsync(actor, request.OfficeId, ct);
        if (!officeResult.Succeeded || officeResult.Value is null)
            return OperationResult<Driver>.Fail(officeResult.Error, officeResult.Code);

        var driver = new Driver
        {
            FullName = name,
            Phone = phone,
            LicenseNumber = string.IsNullOrWhiteSpace(request.LicenseNumber) ? null : request.LicenseNumber!.Trim(),
            NationalId = string.IsNullOrWhiteSpace(request.NationalId) ? null : request.NationalId!.Trim(),
            Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address!.Trim(),
            DefaultPay = request.DefaultPay < 0 ? 0 : request.DefaultPay,
            OfficeId = officeResult.Value.Id,
            IsActive = request.IsActive ?? true,
            CreatedAtUtc = _clock.UtcNow
        };
        if (!TryDate(request.HireDate, out var hire)) return OperationResult<Driver>.Fail("تاريخ التعيين غير صحيح.", "invalid_date");
        driver.HireDate = hire;
        _db.Drivers.Add(driver);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة سائق", "Driver", driver.Id.ToString(), $"سائق {driver.FullName} - {driver.Phone}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Driver>.Ok(driver);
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

    /// <summary>يحوّل تاريخًا نصيًا (yyyy-MM-dd) إلى تاريخ UTC أو null. يرفض النص غير الصحيح.</summary>
    private static bool TryDate(string? raw, out DateTime? value)
    {
        value = null;
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return true;
        if (!DateTime.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed)) return false;
        value = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        return true;
    }

    public async Task<OperationResult> UpdateBusAsync(Actor actor, int id, string number, int capacity, string type,
        string? model = null, string? licenceExpiry = null, string? insuranceExpiry = null,
        int? odometerKm = null, int? kmLastMaintenance = null,
        string? plateNumber = null, string? costCenter = null, string? trackingProviderId = null,
        string? petroappBusId = null, string? trackingProvider = null, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الحافلات من صلاحية المالك أو المدير فقط.", "forbidden");

        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (bus is null) return OperationResult.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");

        var newNumber = (number ?? string.Empty).Trim();
        if (newNumber.Length < 1) return OperationResult.Fail("رقم الحافلة مطلوب.", "invalid_number");
        if (capacity is < 1 or > 80) return OperationResult.Fail("عدد الكراسي يجب أن يكون بين ١ و ٨٠.", "invalid_capacity");
        if (await _db.Buses.AnyAsync(b => b.Id != id && b.Number == newNumber, ct))
            return OperationResult.Fail("رقم الحافلة مستخدم بالفعل.", "duplicate_number");

        if (!TryDate(licenceExpiry, out var lic)) return OperationResult.Fail("تاريخ انتهاء الرخصة غير صحيح (يوم/شهر/سنة).", "invalid_date");
        if (!TryDate(insuranceExpiry, out var ins)) return OperationResult.Fail("تاريخ انتهاء التأمين غير صحيح (يوم/شهر/سنة).", "invalid_date");

        bus.Number = newNumber;
        bus.SeatCapacity = capacity;
        bus.BusType = string.IsNullOrWhiteSpace(type) ? bus.BusType : type!.Trim();
        bus.Model = string.IsNullOrWhiteSpace(model) ? bus.Model : model!.Trim();
        bus.LicenceExpiry = lic;
        bus.InsuranceExpiry = ins;
        bus.OdometerKm = odometerKm;
        bus.KmLastMaintenance = kmLastMaintenance;
        // بيانات التتبع: تُكتب فقط إن أرسلها المالك، ولا تُمسح إن جاءت فارغة.
        if (plateNumber is not null) bus.PlateNumber = string.IsNullOrWhiteSpace(plateNumber) ? bus.PlateNumber : plateNumber!.Trim();
        if (costCenter is not null) bus.CostCenter = string.IsNullOrWhiteSpace(costCenter) ? bus.CostCenter : costCenter!.Trim();
        if (trackingProvider is not null)
        {
            var tp = (trackingProvider ?? string.Empty).Trim();
            bus.TrackingProvider = tp.Length == 0 ? null : tp;
        }
        if (petroappBusId is not null)
        {
            var pid = (petroappBusId ?? string.Empty).Trim();
            bus.PetroappBusId = pid.Length == 0 ? null : pid;
        }
        if (trackingProviderId is not null)
        {
            var tid = (trackingProviderId ?? string.Empty).Trim();
            if (tid.Length == 0) { bus.TrackingProviderId = null; bus.TrackingProvider = null; bus.TrackingLinkedAtUtc = null; }
            else if (!string.Equals(bus.TrackingProviderId, tid, StringComparison.Ordinal))
            {
                bus.TrackingProviderId = tid;
                bus.TrackingLinkedAtUtc = _clock.UtcNow;
            }
        }
        _audit.Log(actor, "تعديل حافلة", "Bus", bus.Id.ToString(), "حافلة " + bus.Number);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> SetBusActiveAsync(Actor actor, int id, bool active, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الحافلات من صلاحية المالك أو المدير فقط.", "forbidden");

        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (bus is null) return OperationResult.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
        if (!active && await _db.Trips.AnyAsync(t => t.BusId == id && t.Status == TripStatus.Scheduled && t.DepartureAtUtc > _clock.UtcNow, ct))
            return OperationResult.Fail("لا يمكن إيقاف حافلة لها رحلات مجدولة قادمة. غيّر حافلة تلك الرحلات أولًا.", "bus_has_trips");

        bus.IsActive = active;
        _audit.Log(actor, active ? "تنشيط حافلة" : "إيقاف حافلة", "Bus", bus.Id.ToString(), "حافلة " + bus.Number);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> UpdateDriverAsync(Actor actor, int id, string fullName, string phone, string? licenseNumber,
        string? licenceExpiry = null, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة السائقين من صلاحية المالك أو المدير فقط.", "forbidden");

        var driver = await _db.Drivers.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (driver is null) return OperationResult.Fail("السائق غير موجود.", "not_found");
        if (!actor.CanAccessOffice(driver.OfficeId)) return OperationResult.Fail("هذا السائق يتبع مكتبًا آخر.", "forbidden");

        var name = (fullName ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult.Fail("اسم السائق مطلوب.", "invalid_name");
        if ((phone ?? string.Empty).Trim().Length < 7) return OperationResult.Fail("رقم هاتف السائق مطلوب.", "invalid_phone");

        driver.FullName = name;
        driver.Phone = phone.Trim();
        driver.LicenseNumber = string.IsNullOrWhiteSpace(licenseNumber) ? null : licenseNumber!.Trim();
        if (!TryDate(licenceExpiry, out var dlic)) return OperationResult.Fail("تاريخ انتهاء رخصة السائق غير صحيح.", "invalid_date");
        driver.LicenceExpiry = dlic;
        _audit.Log(actor, "تعديل سائق", "Driver", driver.Id.ToString(), "سائق " + driver.FullName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>حفظ كامل بيانات السائق من شاشة «السائقون» (القديمة: personForm).</summary>
    public async Task<OperationResult> SaveDriverAsync(Actor actor, int id, CreateDriverRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة السائقين من صلاحية المالك أو المدير فقط.", "forbidden");

        var driver = await _db.Drivers.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (driver is null) return OperationResult.Fail("السائق غير موجود.", "not_found");
        if (!actor.CanAccessOffice(driver.OfficeId)) return OperationResult.Fail("هذا السائق يتبع مكتبًا آخر.", "forbidden");

        var name = (request.FullName ?? string.Empty).Trim();
        var phone = (request.Phone ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult.Fail("اسم السائق مطلوب.", "invalid_name");
        if (phone.Length < 7) return OperationResult.Fail("رقم هاتف السائق مطلوب.", "invalid_phone");
        if (!TryDate(request.LicenceExpiry, out var dlic)) return OperationResult.Fail("تاريخ انتهاء رخصة السائق غير صحيح.", "invalid_date");
        if (!TryDate(request.HireDate, out var hire)) return OperationResult.Fail("تاريخ التعيين غير صحيح.", "invalid_date");
        if (request.OfficeId is int officeId && officeId != driver.OfficeId)
        {
            var officeResult = await ResolveOfficeAsync(actor, officeId, ct);
            if (!officeResult.Succeeded || officeResult.Value is null)
                return OperationResult.Fail(officeResult.Error, officeResult.Code);
            driver.OfficeId = officeResult.Value.Id;
        }

        driver.FullName = name;
        driver.Phone = phone;
        driver.LicenseNumber = string.IsNullOrWhiteSpace(request.LicenseNumber) ? null : request.LicenseNumber!.Trim();
        driver.NationalId = string.IsNullOrWhiteSpace(request.NationalId) ? null : request.NationalId!.Trim();
        driver.Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address!.Trim();
        driver.DefaultPay = request.DefaultPay < 0 ? 0 : request.DefaultPay;
        driver.HireDate = hire;
        driver.LicenceExpiry = dlic;
        if (request.IsActive is bool act) driver.IsActive = act;
        _audit.Log(actor, "تعديل سائق", "Driver", driver.Id.ToString(), "سائق " + driver.FullName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> SetDriverActiveAsync(Actor actor, int id, bool active, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة السائقين من صلاحية المالك أو المدير فقط.", "forbidden");

        var driver = await _db.Drivers.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (driver is null) return OperationResult.Fail("السائق غير موجود.", "not_found");
        if (!actor.CanAccessOffice(driver.OfficeId)) return OperationResult.Fail("هذا السائق يتبع مكتبًا آخر.", "forbidden");
        if (!active && await _db.Trips.AnyAsync(t => t.DriverId == id && t.Status == TripStatus.Scheduled && t.DepartureAtUtc > _clock.UtcNow, ct))
            return OperationResult.Fail("لا يمكن إيقاف سائق له رحلات مجدولة قادمة. غيّر سائق تلك الرحلات أولًا.", "driver_has_trips");

        driver.IsActive = active;
        _audit.Log(actor, active ? "تنشيط سائق" : "إيقاف سائق", "Driver", driver.Id.ToString(), "سائق " + driver.FullName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    // ── تبويبا الصيانة والوقود (شاشة الأسطول القديمة) ─────────────────────────────

    public async Task<IReadOnlyList<BusMaintenance>> ListMaintenanceAsync(Actor actor, int? officeId = null, CancellationToken ct = default)
    {
        var q = _db.BusMaintenances.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(m => m.OfficeId == actor.OfficeId);
        else if (officeId is not null) q = q.Where(m => m.OfficeId == officeId);
        return await q.OrderByDescending(m => m.Date).ThenByDescending(m => m.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<FuelLog>> ListFuelAsync(Actor actor, int? officeId = null, CancellationToken ct = default)
    {
        var q = _db.FuelLogs.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(f => f.OfficeId == actor.OfficeId);
        else if (officeId is not null) q = q.Where(f => f.OfficeId == officeId);
        return await q.OrderByDescending(f => f.Date).ThenByDescending(f => f.Id).ToListAsync(ct);
    }

    public async Task<OperationResult<BusMaintenance>> SaveMaintenanceAsync(Actor actor, int id, MaintenanceRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<BusMaintenance>.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");

        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == request.BusId, ct);
        if (bus is null) return OperationResult<BusMaintenance>.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<BusMaintenance>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
        if (request.Cost <= 0) return OperationResult<BusMaintenance>.Fail("تكلفة الصيانة مطلوبة.", "invalid_cost");
        if (!TryDate(request.Date, out var date) || date is null) return OperationResult<BusMaintenance>.Fail("تاريخ الصيانة غير صحيح.", "invalid_date");
        if (!TryDate(request.NextDate, out var nextDate)) return OperationResult<BusMaintenance>.Fail("تاريخ الصيانة القادمة غير صحيح.", "invalid_date");
        var type = string.IsNullOrWhiteSpace(request.Type) ? "عام" : request.Type!.Trim();

        BusMaintenance row;
        if (id > 0)
        {
            var found = await _db.BusMaintenances.FirstOrDefaultAsync(m => m.Id == id, ct);
            if (found is null) return OperationResult<BusMaintenance>.Fail("سجل الصيانة غير موجود.", "not_found");
            if (!actor.CanAccessOffice(found.OfficeId)) return OperationResult<BusMaintenance>.Fail("هذا السجل يتبع مكتبًا آخر.", "forbidden");
            row = found;
        }
        else
        {
            row = new BusMaintenance { CreatedAtUtc = _clock.UtcNow, UserId = actor.UserId };
            _db.BusMaintenances.Add(row);
        }

        row.BusId = bus.Id;
        row.OfficeId = bus.OfficeId;
        row.Date = date.Value;
        row.Type = type;
        row.Cost = request.Cost;
        row.OdometerKm = request.OdometerKm is > 0 ? request.OdometerKm : null;
        row.NextDate = nextDate;
        row.NextKm = request.NextKm is > 0 ? request.NextKm : null;
        row.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note!.Trim();

        _audit.Log(actor, id > 0 ? "تعديل صيانة" : "تسجيل صيانة", "BusMaintenance", row.Id.ToString(), $"حافلة {bus.Number} — {type}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<BusMaintenance>.Ok(row);
    }

    public async Task<OperationResult<FuelLog>> SaveFuelAsync(Actor actor, int id, FuelRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<FuelLog>.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");

        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == request.BusId, ct);
        if (bus is null) return OperationResult<FuelLog>.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<FuelLog>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
        if (request.Litres <= 0) return OperationResult<FuelLog>.Fail("عدد اللترات مطلوب.", "invalid_litres");
        if (request.Cost <= 0) return OperationResult<FuelLog>.Fail("تكلفة التعبئة مطلوبة.", "invalid_cost");
        if (!TryDate(request.Date, out var date) || date is null) return OperationResult<FuelLog>.Fail("تاريخ التعبئة غير صحيح.", "invalid_date");
        if (request.TripId is > 0 && !await _db.Trips.AnyAsync(t => t.Id == request.TripId, ct))
            return OperationResult<FuelLog>.Fail("الرحلة غير موجودة.", "not_found");

        FuelLog row;
        if (id > 0)
        {
            var found = await _db.FuelLogs.FirstOrDefaultAsync(f => f.Id == id, ct);
            if (found is null) return OperationResult<FuelLog>.Fail("سجل التعبئة غير موجود.", "not_found");
            if (!actor.CanAccessOffice(found.OfficeId)) return OperationResult<FuelLog>.Fail("هذا السجل يتبع مكتبًا آخر.", "forbidden");
            row = found;
        }
        else
        {
            row = new FuelLog { CreatedAtUtc = _clock.UtcNow, UserId = actor.UserId };
            _db.FuelLogs.Add(row);
        }

        row.BusId = bus.Id;
        row.OfficeId = bus.OfficeId;
        row.Date = date.Value;
        row.Litres = request.Litres;
        row.Cost = request.Cost;
        row.OdometerKm = request.OdometerKm is > 0 ? request.OdometerKm : null;
        row.TripId = request.TripId is > 0 ? request.TripId : null;
        row.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note!.Trim();

        _audit.Log(actor, id > 0 ? "تعديل تعبئة وقود" : "تسجيل تعبئة وقود", "FuelLog", row.Id.ToString(), $"حافلة {bus.Number} — {request.Litres:0.##} لتر");
        await _db.SaveChangesAsync(ct);
        return OperationResult<FuelLog>.Ok(row);
    }

    // ── الإبطال بدل الحذف (قرار المالك ٢٧ ديسمبر) ────────────────────────────────
    // لا يُحذف سجل صيانة ولا تعبئة أبدًا: يُوسم ملغى بسبب ووقت وفاعل، فيبقى في الشاشة
    // مشطوبًا ويخرج من المجاميع والتقارير والتنبيهات. والإرجاع يمحو الوسم مع سطر سجل.

    public async Task<OperationResult> SetMaintenanceVoidAsync(Actor actor, int id, bool voided, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var row = await _db.BusMaintenances.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (row is null) return OperationResult.Fail("سجل الصيانة غير موجود.", "not_found");
        if (!actor.CanAccessOffice(row.OfficeId)) return OperationResult.Fail("هذا السجل يتبع مكتبًا آخر.", "forbidden");
        if (voided && row.VoidedAtUtc is not null) return OperationResult.Fail("هذا السجل ملغى أصلًا.", "already_voided");
        if (!voided && row.VoidedAtUtc is null) return OperationResult.Fail("هذا السجل ساري أصلًا.", "not_voided");
        var clean = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim();
        if (voided && clean is null) return OperationResult.Fail("سبب الإبطال مطلوب.", "reason_required");

        row.VoidedAtUtc = voided ? _clock.UtcNow : null;
        row.VoidedByUserId = voided ? actor.UserId : null;
        row.VoidReason = voided ? clean : null;
        var bus = await _db.Buses.Where(b => b.Id == row.BusId).Select(b => b.Number).FirstOrDefaultAsync(ct);
        _audit.Log(actor, voided ? "إبطال صيانة" : "إرجاع صيانة", "BusMaintenance", row.Id.ToString(),
            $"حافلة {bus} — {row.Type}" + (voided ? " — السبب: " + clean : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> SetFuelVoidAsync(Actor actor, int id, bool voided, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var row = await _db.FuelLogs.FirstOrDefaultAsync(f => f.Id == id, ct);
        if (row is null) return OperationResult.Fail("سجل التعبئة غير موجود.", "not_found");
        if (!actor.CanAccessOffice(row.OfficeId)) return OperationResult.Fail("هذا السجل يتبع مكتبًا آخر.", "forbidden");
        if (voided && row.VoidedAtUtc is not null) return OperationResult.Fail("هذه التعبئة ملغاة أصلًا.", "already_voided");
        if (!voided && row.VoidedAtUtc is null) return OperationResult.Fail("هذه التعبئة سارية أصلًا.", "not_voided");
        var clean = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim();
        if (voided && clean is null) return OperationResult.Fail("سبب الإبطال مطلوب.", "reason_required");

        row.VoidedAtUtc = voided ? _clock.UtcNow : null;
        row.VoidedByUserId = voided ? actor.UserId : null;
        row.VoidReason = voided ? clean : null;
        var bus = await _db.Buses.Where(b => b.Id == row.BusId).Select(b => b.Number).FirstOrDefaultAsync(ct);
        _audit.Log(actor, voided ? "إبطال تعبئة وقود" : "إرجاع تعبئة وقود", "FuelLog", row.Id.ToString(),
            $"حافلة {bus} — {row.Litres:0.##} لتر" + (voided ? " — السبب: " + clean : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    // ── مستندات الأسطول (fdocs) ────────────────────────────────────────────────

    public async Task<IReadOnlyList<FleetDocument>> ListDocumentsAsync(Actor actor, int? officeId = null, CancellationToken ct = default)
    {
        var q = _db.FleetDocuments.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(d => d.OfficeId == actor.OfficeId);
        else if (officeId is not null) q = q.Where(d => d.OfficeId == officeId);
        return await q.OrderBy(d => d.ExpiresAt == null).ThenBy(d => d.ExpiresAt).ThenBy(d => d.Id).ToListAsync(ct);
    }

    public async Task<OperationResult<FleetDocument>> SaveDocumentAsync(Actor actor, int id, FleetDocumentRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<FleetDocument>.Fail("مستندات الأسطول للمدير والمحاسب فقط.", "forbidden");

        var ownerType = (request.OwnerType ?? "bus").Trim();
        if (ownerType is not ("bus" or "driver"))
            return OperationResult<FleetDocument>.Fail("جهة المستند غير صحيحة.", "invalid_owner");

        int officeId;
        if (ownerType == "bus")
        {
            var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == request.OwnerId, ct);
            if (bus is null) return OperationResult<FleetDocument>.Fail("الحافلة غير موجودة.", "not_found");
            if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<FleetDocument>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
            officeId = bus.OfficeId;
        }
        else
        {
            var driver = await _db.Drivers.FirstOrDefaultAsync(d => d.Id == request.OwnerId, ct);
            if (driver is null) return OperationResult<FleetDocument>.Fail("السائق غير موجود.", "not_found");
            if (!actor.CanAccessOffice(driver.OfficeId)) return OperationResult<FleetDocument>.Fail("هذا السائق يتبع مكتبًا آخر.", "forbidden");
            officeId = driver.OfficeId;
        }

        var kind = string.IsNullOrWhiteSpace(request.Kind) ? "أخرى" : request.Kind!.Trim();
        if (!FleetDocument.Kinds.Contains(kind))
            return OperationResult<FleetDocument>.Fail("نوع المستند غير معروف.", "invalid_kind");
        if (!TryDate(request.ExpiresAt, out var expires))
            return OperationResult<FleetDocument>.Fail("تاريخ انتهاء المستند غير صحيح.", "invalid_date");

        var url = (request.Url ?? string.Empty).Trim();
        if (url.Length > 0 && !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return OperationResult<FleetDocument>.Fail("رابط المستند يجب أن يبدأ بـ http أو https.", "invalid_url");

        FleetDocument row;
        if (id > 0)
        {
            var found = await _db.FleetDocuments.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (found is null) return OperationResult<FleetDocument>.Fail("المستند غير موجود.", "not_found");
            if (!actor.CanAccessOffice(found.OfficeId)) return OperationResult<FleetDocument>.Fail("هذا المستند يتبع مكتبًا آخر.", "forbidden");
            row = found;
        }
        else
        {
            row = new FleetDocument { CreatedAtUtc = _clock.UtcNow, UserId = actor.UserId };
            _db.FleetDocuments.Add(row);
        }

        row.OfficeId = officeId;
        row.OwnerType = ownerType;
        row.OwnerId = request.OwnerId;
        row.Kind = kind;
        row.Number = string.IsNullOrWhiteSpace(request.Number) ? null : request.Number!.Trim();
        row.ExpiresAt = expires;
        row.Url = url.Length == 0 ? null : url;
        row.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note!.Trim();

        _audit.Log(actor, id > 0 ? "تعديل مستند أسطول" : "تسجيل مستند أسطول", "FleetDocument", row.Id.ToString(), kind);
        await _db.SaveChangesAsync(ct);
        return OperationResult<FleetDocument>.Ok(row);
    }

    public async Task<OperationResult> DeleteDocumentAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("مستندات الأسطول للمدير والمحاسب فقط.", "forbidden");

        var doc = await _db.FleetDocuments.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return OperationResult.Fail("المستند غير موجود.", "not_found");
        if (!actor.CanAccessOffice(doc.OfficeId)) return OperationResult.Fail("هذا المستند يتبع مكتبًا آخر.", "forbidden");

        _db.FleetDocuments.Remove(doc);
        _audit.Log(actor, "حذف مستند أسطول", "FleetDocument", id.ToString(), doc.Kind);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    // ===== البند ٢٢: طلبات تجديد الرخص والتأمين =====

    public async Task<IReadOnlyList<FleetRenewalRequest>> ListRenewalRequestsAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.FleetRenewalRequests.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(r => r.OfficeId == oid);
        return await q.OrderBy(r => r.Status).ThenBy(r => r.CurrentExpiry).ThenByDescending(r => r.Id).Take(300).ToListAsync(ct);
    }

    public async Task<OperationResult<FleetRenewalRequest>> CreateRenewalRequestAsync(Actor actor, int busId, int? documentId,
        string? kind, DateTime? currentExpiry, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<FleetRenewalRequest>.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<FleetRenewalRequest>.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<FleetRenewalRequest>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
        FleetDocument? doc = null;
        if (documentId is > 0)
        {
            doc = await _db.FleetDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct);
            if (doc is not null)
            {
                kind ??= doc.Kind;
                currentExpiry ??= doc.ExpiresAt;
            }
        }
        var r = new FleetRenewalRequest
        {
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            DocumentId = doc?.Id,
            Kind = string.IsNullOrWhiteSpace(kind) ? "رخصة حافلة" : kind!.Trim(),
            CurrentExpiry = currentExpiry,
            Status = RenewalStatus.Open,
            RequestedAtUtc = _clock.UtcNow,
            RequestedByUserId = actor.UserId,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim()
        };
        _db.FleetRenewalRequests.Add(r);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب تجديد رخصة/تأمين", "FleetRenewalRequest", r.Id.ToString(),
            $"حافلة {bus.Number} — {r.Kind} — ينتهي {r.CurrentExpiry:yyyy-MM-dd}");
        return OperationResult<FleetRenewalRequest>.Ok(r);
    }

    /// <summary>إنجاز الطلب: يُسجَّل تاريخه، ويُحدَّث تاريخ انتهاء المستند المرتبط إن أُدخل تاريخ جديد.</summary>
    public async Task<OperationResult> CompleteRenewalRequestAsync(Actor actor, int id, DateTime? newExpiry, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var r = await _db.FleetRenewalRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return OperationResult.Fail("الطلب غير موجود.", "not_found");
        if (r.Status != RenewalStatus.Open) return OperationResult.Fail("الطلب ليس مفتوحًا.", "not_open");
        r.Status = RenewalStatus.Done;
        r.DoneAtUtc = _clock.UtcNow;
        r.DoneByUserId = actor.UserId;
        r.NewExpiry = newExpiry;
        if (!string.IsNullOrWhiteSpace(note)) r.Note = note!.Trim();
        if (r.DocumentId is int docId && newExpiry is not null)
        {
            var doc = await _db.FleetDocuments.FirstOrDefaultAsync(d => d.Id == docId, ct);
            if (doc is not null) doc.ExpiresAt = newExpiry;
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إنجاز تجديد رخصة/تأمين", "FleetRenewalRequest", r.Id.ToString(),
            $"الطلب {r.Id} — {r.Kind} — انتهاء جديد {newExpiry:yyyy-MM-dd}");
        return OperationResult.Ok();
    }

    public async Task<OperationResult> CancelRenewalRequestAsync(Actor actor, int id, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var r = await _db.FleetRenewalRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return OperationResult.Fail("الطلب غير موجود.", "not_found");
        if (r.Status != RenewalStatus.Open) return OperationResult.Fail("الطلب ليس مفتوحًا.", "not_open");
        r.Status = RenewalStatus.Cancelled;
        if (!string.IsNullOrWhiteSpace(note)) r.Note = note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء طلب تجديد", "FleetRenewalRequest", r.Id.ToString(), r.Note);
        return OperationResult.Ok();
    }

    // ===== البند ٢١: وثائق التأمين وأقساطها =====

    public async Task<IReadOnlyList<FleetInsurancePolicy>> ListInsurancePoliciesAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.FleetInsurancePolicies.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(p => p.OfficeId == oid);
        var list = await q.OrderBy(p => p.EndDate).ThenBy(p => p.Id).Take(200).ToListAsync(ct);
        if (list.Count == 0) return list;
        var ids = list.Select(p => p.Id).ToList();
        var inst = await _db.FleetInsuranceInstallments.AsNoTracking().Where(i => ids.Contains(i.PolicyId)).ToListAsync(ct);
        foreach (var p in list) p.Installments = inst.Where(i => i.PolicyId == p.Id).OrderBy(i => i.Seq).ToList();
        return list;
    }

    /// <summary>إنشاء وثيقة تأمين وتوليد أقساطها بالتساوي — آخر قسط يأخذ الباقي بالقروش.</summary>
    public async Task<OperationResult<FleetInsurancePolicy>> CreateInsurancePolicyAsync(Actor actor, int busId, string? company,
        string? policyNumber, DateTime start, DateTime end, decimal totalPremium, int count, string? note,
        CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<FleetInsurancePolicy>.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<FleetInsurancePolicy>.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<FleetInsurancePolicy>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
        if (string.IsNullOrWhiteSpace(company)) return OperationResult<FleetInsurancePolicy>.Fail("اسم شركة التأمين مطلوب.", "invalid_company");
        totalPremium = decimal.Round(Math.Max(0m, totalPremium), 2);
        if (totalPremium <= 0) return OperationResult<FleetInsurancePolicy>.Fail("قيمة التأمين مطلوبة.", "invalid_amount");
        if (end < start) return OperationResult<FleetInsurancePolicy>.Fail("تاريخ النهاية قبل البداية.", "invalid_dates");
        count = Math.Clamp(count <= 0 ? 1 : count, 1, 24);

        var policy = new FleetInsurancePolicy
        {
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            Company = company!.Trim(),
            PolicyNumber = string.IsNullOrWhiteSpace(policyNumber) ? null : policyNumber!.Trim(),
            StartDate = start.Date,
            EndDate = end.Date,
            TotalPremium = totalPremium,
            InstallmentCount = count,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedAtUtc = _clock.UtcNow,
            UserId = actor.UserId
        };
        // توزيع الأقساط بالتساوي على أشهر التغطية، وآخر قسط يأخذ الباقي حتى لا يضيع قرش.
        var per = decimal.Round(totalPremium / count, 2);
        var months = Math.Max(1, (int)Math.Ceiling((end.Date - start.Date).TotalDays / 30.0));
        var stepDays = Math.Max(1, months / count * 30);
        for (var i = 0; i < count; i++)
        {
            var amount = i == count - 1 ? decimal.Round(totalPremium - per * (count - 1), 2) : per;
            policy.Installments.Add(new FleetInsuranceInstallment
            {
                Seq = i + 1,
                DueDate = start.Date.AddDays(stepDays * i),
                Amount = amount
            });
        }
        _db.FleetInsurancePolicies.Add(policy);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "وثيقة تأمين", "FleetInsurancePolicy", policy.Id.ToString(),
            $"حافلة {bus.Number} — {policy.Company} — {Fmt.Money(totalPremium)} على {count} قسط");
        return OperationResult<FleetInsurancePolicy>.Ok(policy);
    }

    /// <summary>سداد قسط: يُسجَّل مصروفًا على «تراخيص» لخزينة مكتب الحافلة ويُعلَّم القسط مدفوعًا.</summary>
    public async Task<OperationResult> PayInsuranceInstallmentAsync(Actor actor, int installmentId, decimal? amount,
        CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("سداد الأقساط من صلاحية المالك أو المحاسب.", "forbidden");
        var inst = await _db.FleetInsuranceInstallments.FirstOrDefaultAsync(i => i.Id == installmentId, ct);
        if (inst is null) return OperationResult.Fail("القسط غير موجود.", "not_found");
        if (inst.PaidAtUtc is not null) return OperationResult.Fail("هذا القسط مسدَّد بالفعل.", "already_paid");
        var policy = await _db.FleetInsurancePolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == inst.PolicyId, ct);
        if (policy is null) return OperationResult.Fail("الوثيقة غير موجودة.", "not_found");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == policy.BusId, ct);
        var pay = decimal.Round(Math.Max(0m, amount ?? inst.Amount), 2);
        if (pay <= 0) return OperationResult.Fail("مبلغ السداد مطلوب.", "invalid_amount");

        var expenses = new ExpenseService(_db, _clock, _audit);
        var expense = await expenses.AddAsync(actor, policy.OfficeId, "تراخيص", pay,
            $"قسط تأمين {inst.Seq}/{policy.InstallmentCount} — {policy.Company}" + (bus is null ? "" : $" — حافلة {bus.Number}"),
            policy.BusId, ct);
        if (!expense.Succeeded) return OperationResult.Fail(expense.Error, expense.Code);

        inst.PaidAtUtc = _clock.UtcNow;
        inst.PaidAmount = pay;
        inst.ExpenseId = expense.Value!.Id;
        inst.PaidByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "سداد قسط تأمين", "FleetInsuranceInstallment", inst.Id.ToString(),
            $"وثيقة {policy.Id} — قسط {inst.Seq}/{policy.InstallmentCount} — {Fmt.Money(pay)}" + (bus is null ? "" : $" — حافلة {bus.Number}"));
        return OperationResult.Ok();
    }
}
