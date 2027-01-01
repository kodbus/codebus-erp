using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الصيانة الوقائية (البند ١–٣ من أمر المالك ٢٨ ديسمبر): جدول لكل حافلة وصنف بالكيلومتر والزمن،
/// وتنبيه مبكر قبل ٥٠٠ كم أو ٧ أيام، ولوحة «ما يستحق هذا الأسبوع» مرتبة بالأولوية.
/// </summary>
public sealed class PreventiveService
{
    public const int WarnKm = 500;
    public const int WarnDays = 7;

    public enum State { Ok, DueSoon, Overdue, Unknown }

    public sealed record Due(int PlanId, int BusId, string BusNumber, string ItemType, State State,
        int? KmLeft, int? DaysLeft, int Priority, string Reason);

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PreventiveService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    /// <summary>يُنشئ الجدول عند أول استخدام عبر التعريف الموحّد في المهيّئ (عطب ٢٨ ديسمبر: ٢٠٨ على الحيّة).</summary>
    public Task EnsureTableAsync(CancellationToken ct = default)
        => CodeBus.Core.Data.DatabaseInitializer.EnsureFleetMaintenanceTablesAsync(_db, ct);

    /// <summary>بنود الصيانة الوقائية: لحافلة بعينها أو لكل حافلات مكاتب المستخدم. قراءة فقط.</summary>
    public async Task<List<PreventivePlan>> ListAsync(Actor actor, int? busId = null, CancellationToken ct = default)
    {
        var q = _db.PreventivePlans.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(p => p.OfficeId == oid);
        if (busId is int b) q = q.Where(p => p.BusId == b);
        return await q.OrderBy(p => p.BusId).ThenBy(p => p.ItemType).ToListAsync(ct);
    }

    public async Task<OperationResult<PreventivePlan>> SaveAsync(Actor actor, int id, int busId, string? itemType,
        int kmInterval, int daysInterval, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<PreventivePlan>.Fail("جدول الصيانة الوقائية من صلاحية المالك أو المدير أو مسؤول الصيانة.", "forbidden");
        var item = (itemType ?? string.Empty).Trim();
        if (!PreventiveItems.IsKnown(item))
            return OperationResult<PreventivePlan>.Fail("اختر صنف صيانة من القائمة.", "invalid_item");
        if (kmInterval < 0 || daysInterval < 0)
            return OperationResult<PreventivePlan>.Fail("الدورة لا تكون سالبة.", "invalid_interval");
        if (kmInterval == 0 && daysInterval == 0)
            return OperationResult<PreventivePlan>.Fail("حدّد دورة بالكيلومتر أو بالزمن.", "no_interval");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<PreventivePlan>.Fail("الحافلة غير موجودة.", "bus_not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<PreventivePlan>.Fail("الحافلة لمكتب آخر.", "forbidden_office");

        var plan = id > 0 ? await _db.PreventivePlans.FirstOrDefaultAsync(p => p.Id == id, ct) : null;
        if (plan is null)
        {
            plan = new PreventivePlan
            {
                BusId = busId,
                OfficeId = bus.OfficeId,
                ItemType = item,
                CreatedAtUtc = _clock.UtcNow,
                CreatedBy = actor.UserName
            };
            _db.PreventivePlans.Add(plan);
        }
        plan.ItemType = item;
        plan.KmInterval = kmInterval;
        plan.DaysInterval = daysInterval;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "جدول صيانة وقائية", "PreventivePlan", plan.Id.ToString(),
            $"{bus.Number} — {item} — كل {kmInterval} كم / {daysInterval} يوم");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PreventivePlan>.Ok(plan);
    }

    /// <summary>تسجيل تنفيذ الصنف: يُحدَّث آخر تنفيذ بالتاريخ والكيلومتر الحالي للحافلة.</summary>
    public async Task<OperationResult> MarkDoneAsync(Actor actor, int planId, int? odometerKm, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("تسجيل التنفيذ من صلاحية المالك أو المدير أو مسؤول الصيانة.", "forbidden");
        var plan = await _db.PreventivePlans.FirstOrDefaultAsync(p => p.Id == planId, ct);
        if (plan is null) return OperationResult.Fail("الصنف غير موجود.", "not_found");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == plan.BusId, ct);
        plan.LastDoneAtUtc = _clock.UtcNow;
        plan.LastDoneKm = odometerKm ?? bus?.OdometerKm;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تنفيذ صيانة وقائية", "PreventivePlan", plan.Id.ToString(),
            $"{bus?.Number} — {plan.ItemType} — {plan.LastDoneKm} كم");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>حالة صنف واحد الآن.</summary>
    public static (State State, int? KmLeft, int? DaysLeft) Evaluate(PreventivePlan plan, int? odometerKm, DateTime nowUtc)
    {
        int? kmLeft = null, daysLeft = null;
        if (plan.KmInterval > 0)
        {
            var doneKm = plan.LastDoneKm ?? 0;
            var current = odometerKm ?? 0;
            if (current > 0 && doneKm > 0) kmLeft = plan.KmInterval - (current - doneKm);
            else kmLeft = plan.KmInterval;   // بلا قراءة عداد: يُحسب من الصفر لا يُعلَن متأخرًا
        }
        if (plan.DaysInterval > 0)
            daysLeft = plan.DaysInterval - (int)(nowUtc.Date - (plan.LastDoneAtUtc?.Date ?? nowUtc.Date)).TotalDays;

        var overdue = (kmLeft is int k && k <= 0) || (daysLeft is int d && d <= 0);
        var soon = (kmLeft is int k2 && k2 <= WarnKm) || (daysLeft is int d2 && d2 <= WarnDays);
        return (overdue ? State.Overdue : soon ? State.DueSoon : State.Ok, kmLeft, daysLeft);
    }

    /// <summary>لوحة «ما يستحق هذا الأسبوع»: المتأخر أولًا ثم القريب، مرتبة بالأولوية.</summary>
    public async Task<List<Due>> DueThisWeekAsync(Actor actor, CancellationToken ct = default)
    {
        var plans = await ListAsync(actor, null, ct);
        if (plans.Count == 0) return new List<Due>();
        var busIds = plans.Select(p => p.BusId).Distinct().ToList();
        var buses = await _db.Buses.AsNoTracking().Where(b => busIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Number, b.OdometerKm }).ToListAsync(ct);
        var byId = buses.ToDictionary(b => b.Id);
        var now = _clock.UtcNow;
        var list = new List<Due>();
        foreach (var p in plans.Where(p => p.IsActive))
        {
            if (!byId.TryGetValue(p.BusId, out var bus)) continue;
            var (state, kmLeft, daysLeft) = Evaluate(p, bus.OdometerKm, now);
            if (state == State.Ok) continue;
            // الأولوية: المتأخر أولًا، ثم الأقل متبقّيًا (كم أو يومًا)
            var gap = Math.Min(kmLeft ?? int.MaxValue, (daysLeft ?? int.MaxValue) * 100);
            var priority = state == State.Overdue ? gap : 10000 + gap;
            var reason = state == State.Overdue
                ? (kmLeft is int k && k <= 0 ? $"تجاوز بالكيلومتر {Math.Abs(k)} كم" : $"تجاوز بالزمن {Math.Abs(daysLeft ?? 0)} يوم")
                : (kmLeft is int k2 && k2 <= WarnKm ? $"باقٍ {k2} كم" : $"باقٍ {daysLeft} يوم");
            list.Add(new Due(p.Id, p.BusId, bus.Number, p.ItemType, state, kmLeft, daysLeft, priority, reason));
        }
        return list.OrderBy(d => d.Priority).ThenBy(d => d.BusNumber).ToList();
    }
}
