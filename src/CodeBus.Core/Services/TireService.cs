using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الإطارات (بندا المالك ٧–٨): سجل إطار بإطار، تنبيه العمر بالكيلومتر وبعمق النقشة،
/// تدوير المواضع، وتقرير استهلاك إطارات كل حافلة. لا حذف: الإزالة تُسجَّل بسببها.
/// </summary>
public sealed class TireService
{
    public const int DefaultLifeKm = 60000;
    public const decimal TreadWarnMm = 3.0m;

    public sealed record Due(int TireId, int BusId, string BusNumber, string SerialNumber, string Position,
        string Reason, int KmRun, decimal? TreadMm);

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly SettingsService _settings;

    public TireService(CodeBusDbContext db, IAppClock clock, AuditService audit, SettingsService settings)
    {
        _db = db; _clock = clock; _audit = audit; _settings = settings;
    }

    /// <summary>يُنشئ الجدول عند أول استخدام عبر التعريف الموحّد في المهيّئ (عطب ٢٨ ديسمبر: ٢٠٨ على الحيّة).</summary>
    public Task EnsureTableAsync(CancellationToken ct = default)
        => CodeBus.Core.Data.DatabaseInitializer.EnsureFleetMaintenanceTablesAsync(_db, ct);

    /// <summary>عمر الإطار الافتراضي بالكيلومتر من الإعدادات (fleet.tireLifeKm)، وإلا القيمة الافتراضية.</summary>
    public async Task<int> LifeKmAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync("fleet.tireLifeKm", DefaultLifeKm.ToString(), ct);
        return int.TryParse(raw, out var v) && v > 0 ? v : DefaultLifeKm;
    }

    public async Task<List<Tire>> ListAsync(Actor actor, int? busId = null, bool includeRemoved = false, CancellationToken ct = default)
    {
        var q = _db.Tires.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(t => t.OfficeId == oid);
        if (busId is int b) q = q.Where(t => t.BusId == b);
        if (!includeRemoved) q = q.Where(t => t.IsActive);
        return await q.OrderBy(t => t.BusId).ThenBy(t => t.Position).ToListAsync(ct);
    }

    public async Task<OperationResult<Tire>> InstallAsync(Actor actor, int busId, string? serialNumber, string? position,
        string? brand, string? size, int installedKm, decimal? treadDepthMm, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Tire>.Fail("سجل الإطارات من صلاحية المالك أو المدير أو مسؤول الصيانة.", "forbidden");
        var serial = (serialNumber ?? string.Empty).Trim();
        if (serial.Length < 2) return OperationResult<Tire>.Fail("رقم الإطار مطلوب.", "invalid_serial");
        var pos = (position ?? string.Empty).Trim();
        if (!TirePositions.IsKnown(pos)) return OperationResult<Tire>.Fail("اختر موضعًا من قائمة المواضع.", "invalid_position");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<Tire>.Fail("الحافلة غير موجودة.", "bus_not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<Tire>.Fail("الحافلة لمكتب آخر.", "forbidden_office");
        // لا يجلس إطاران على موضع واحد في الحافلة نفسها
        if (await _db.Tires.AnyAsync(t => t.BusId == busId && t.IsActive && t.Position == pos, ct))
            return OperationResult<Tire>.Fail($"الموضع «{pos}» مشغول بإطار آخر على هذه الحافلة.", "position_busy");

        var now = _clock.UtcNow;
        var tire = new Tire
        {
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            SerialNumber = serial,
            Position = pos,
            Brand = string.IsNullOrWhiteSpace(brand) ? null : brand!.Trim(),
            Size = string.IsNullOrWhiteSpace(size) ? null : size!.Trim(),
            InstalledAtUtc = now,
            InstalledKm = installedKm > 0 ? installedKm : (bus.OdometerKm ?? 0),
            TreadDepthMm = treadDepthMm,
            TreadCheckedAtUtc = treadDepthMm is null ? null : now,
            IsActive = true,
            CreatedAtUtc = now,
            CreatedBy = actor.UserName
        };
        _db.Tires.Add(tire);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تركيب إطار", "Tire", tire.Id.ToString(),
            $"{bus.Number} — إطار {serial} — {pos} — {tire.InstalledKm} كم");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Tire>.Ok(tire);
    }

    /// <summary>تدوير: نقل إطار قائم إلى موضع آخر (يُسجَّل في التدقيق، ولا يُفقد سجله).</summary>
    public async Task<OperationResult> RotateAsync(Actor actor, int tireId, string? newPosition, int? odometerKm, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("تدوير الإطارات من صلاحية المالك أو المدير أو مسؤول الصيانة.", "forbidden");
        var tire = await _db.Tires.FirstOrDefaultAsync(t => t.Id == tireId, ct);
        if (tire is null) return OperationResult.Fail("الإطار غير موجود.", "not_found");
        if (!tire.IsActive) return OperationResult.Fail("الإطار مُزال من الخدمة.", "removed");
        var pos = (newPosition ?? string.Empty).Trim();
        if (!TirePositions.IsKnown(pos)) return OperationResult.Fail("اختر موضعًا صحيحًا.", "invalid_position");
        if (await _db.Tires.AnyAsync(t => t.BusId == tire.BusId && t.IsActive && t.Position == pos && t.Id != tire.Id, ct))
            return OperationResult.Fail($"الموضع «{pos}» مشغول بإطار آخر.", "position_busy");
        var from = tire.Position;
        tire.Position = pos;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تدوير إطار", "Tire", tire.Id.ToString(),
            $"{tire.SerialNumber}: {from} ← {pos}" + (odometerKm is int km ? $" — {km} كم" : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>قياس عمق النقشة (يُسجَّل بالتاريخ ويُستخدم في التنبيه).</summary>
    public async Task<OperationResult> CheckTreadAsync(Actor actor, int tireId, decimal treadDepthMm, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("قياس النقشة من صلاحية إدارة الأسطول.", "forbidden");
        var tire = await _db.Tires.FirstOrDefaultAsync(t => t.Id == tireId, ct);
        if (tire is null) return OperationResult.Fail("الإطار غير موجود.", "not_found");
        if (treadDepthMm < 0 || treadDepthMm > 40) return OperationResult.Fail("عمق النقشة غير منطقي.", "invalid_depth");
        tire.TreadDepthMm = treadDepthMm;
        tire.TreadCheckedAtUtc = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>إزالة إطار من الخدمة بسبب مكتوب — السجل يبقى.</summary>
    public async Task<OperationResult> RemoveAsync(Actor actor, int tireId, string? reason, int? odometerKm, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إزالة الإطار من صلاحية إدارة الأسطول.", "forbidden");
        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 3) return OperationResult.Fail("سبب الإزالة مطلوب مكتوبًا.", "reason_required");
        var tire = await _db.Tires.FirstOrDefaultAsync(t => t.Id == tireId, ct);
        if (tire is null) return OperationResult.Fail("الإطار غير موجود.", "not_found");
        if (!tire.IsActive) return OperationResult.Fail("الإطار مُزال بالفعل.", "already_removed");
        tire.IsActive = false;
        tire.RemovedAtUtc = _clock.UtcNow;
        tire.RemovedKm = odometerKm;
        tire.RemovedReason = why;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إزالة إطار", "Tire", tire.Id.ToString(), $"{tire.SerialNumber} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>الإطارات التي تستحق تغييرًا: تجاوزت عمرها بالكيلومتر أو نزلت النقشة عن الحد.</summary>
    public async Task<List<Due>> DueAsync(Actor actor, CancellationToken ct = default)
    {
        var lifeKm = await LifeKmAsync(ct);
        var tires = await ListAsync(actor, null, false, ct);
        if (tires.Count == 0) return new List<Due>();
        var busIds = tires.Select(t => t.BusId).Distinct().ToList();
        var buses = await _db.Buses.AsNoTracking().Where(b => busIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Number, b.OdometerKm }).ToListAsync(ct);
        var byId = buses.ToDictionary(b => b.Id);
        var list = new List<Due>();
        foreach (var t in tires)
        {
            if (!byId.TryGetValue(t.BusId, out var bus)) continue;
            var run = Math.Max(0, (bus.OdometerKm ?? 0) - t.InstalledKm);
            string? reason = null;
            // النقشة أولًا (سلامة فورية)، ثم عمر الإطار بالكيلومتر.
            if (t.TreadDepthMm is decimal d && d <= TreadWarnMm) reason = $"عمق النقشة {d:0.#} مم (الحد {TreadWarnMm:0.#})";
            else if (run >= lifeKm) reason = $"عمر الإطار {run} كم (الحد {lifeKm})";
            if (reason is null) continue;
            list.Add(new Due(t.Id, t.BusId, bus.Number, t.SerialNumber, t.Position, reason, run, t.TreadDepthMm));
        }
        return list.OrderByDescending(d => d.KmRun).ToList();
    }

    /// <summary>تقرير استهلاك إطارات كل حافلة: عدد الإطارات، متوسط ما قطعه كل إطار، وعدد المُزال.</summary>
    public async Task<List<(int BusId, string BusNumber, int Active, int Removed, int AvgKm)>> ConsumptionAsync(Actor actor, CancellationToken ct = default)
    {
        var all = await ListAsync(actor, null, true, ct);
        var buses = await _db.Buses.AsNoTracking().Select(b => new { b.Id, b.Number, b.OdometerKm }).ToListAsync(ct);
        var result = new List<(int, string, int, int, int)>();
        foreach (var b in buses)
        {
            var mine = all.Where(t => t.BusId == b.Id).ToList();
            if (mine.Count == 0) continue;
            var active = mine.Count(t => t.IsActive);
            var removed = mine.Count(t => !t.IsActive);
            var runs = mine.Select(t => Math.Max(0, (t.RemovedKm ?? b.OdometerKm ?? 0) - t.InstalledKm)).ToList();
            var avg = runs.Count > 0 ? (int)runs.Average() : 0;
            result.Add((b.Id, b.Number, active, removed, avg));
        }
        return result.OrderBy(r => r.Item2).ToList();
    }
}
