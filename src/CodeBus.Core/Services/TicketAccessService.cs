using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// قاعدة فتح التذكرة بالمعرّف (عطل ٢٦ ديسمبر): المشرف كان يُرفض على تذكرة رحلة مسندة إليه
/// لأن القاعدة كانت «الموظف يفتح تذكرة أصدرها هو فقط». القاعدة الآن موحّدة ومستخدمة في
/// البحث (BarcodeService) وفي العرض (TicketsController) حتى لا ينتقل العطل بينهما.
/// </summary>
public static class TicketAccessService
{
    /// <summary>أدوار ترى كل التذاكر بلا قيد.</summary>
    public static bool SeesAllTickets(Actor actor) => actor.Role is Role.Owner or Role.Manager or Role.Accountant;

    /// <summary>هل يملك هذا الحساب سجل مشرف مسندة إليه الرحلة؟</summary>
    public static async Task<bool> OwnsTripAsSupervisorAsync(CodeBusDbContext db, Actor actor, int? tripId, CancellationToken ct = default)
    {
        if (tripId is not int tid) return false;
        var supId = await db.Trips.AsNoTracking().Where(t => t.Id == tid).Select(t => t.SupervisorId).FirstOrDefaultAsync(ct);
        if (supId is null) return false;
        return await db.Supervisors.AsNoTracking().AnyAsync(s => s.UserId == actor.UserId && s.Id == supId.Value, ct);
    }

    /// <summary>هل يفتح هذا الحساب تذكرة هذا المكتب/الرحلة/البائع؟</summary>
    public static async Task<bool> CanOpenAsync(CodeBusDbContext db, Actor actor, int ticketId, CancellationToken ct = default)
    {
        var t = await db.Tickets.AsNoTracking()
            .Where(x => x.Id == ticketId)
            .Select(x => new { x.Id, x.OfficeId, x.IssuedByUserId, x.TripId })
            .FirstOrDefaultAsync(ct);
        if (t is null) return false;
        if (SeesAllTickets(actor)) return true;
        if (t.IssuedByUserId == actor.UserId) return true;
        if (actor.OfficeId is int oid && t.OfficeId == oid) return true;
        return await OwnsTripAsSupervisorAsync(db, actor, t.TripId, ct);
    }
}
