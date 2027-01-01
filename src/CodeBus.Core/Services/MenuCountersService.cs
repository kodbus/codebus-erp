using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٧١ (طلب المالك ٢٤ ديسمبر): عدّادات بنود القائمة — رقم أحمر صغير بجانب اسم البند،
/// يختفي إذا كان صفرًا، ولا يظهر إلا لمن يملك صلاحية رؤية البند.
/// الموافقات: بانتظار موافقتي · إلغاء الحجوزات: بانتظار الموافقة + بانتظار الصرف ·
/// حركة تشغيل اليوم: الرحلات التي تحتاج قرارًا · الحجوزات المؤقتة: السارية الآن.
/// </summary>
public sealed class MenuCountersService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly ApprovalService _approvals;
    private readonly CancellationService _cancellations;
    private readonly OperationsService _operations;
    private readonly HoldService _holds;

    public MenuCountersService(CodeBusDbContext db, IAppClock clock, ApprovalService approvals,
        CancellationService cancellations, OperationsService operations, HoldService holds)
    {
        _db = db; _clock = clock; _approvals = approvals; _cancellations = cancellations;
        _operations = operations; _holds = holds;
    }

    public sealed record Counters(int Approvals, int Cancellations, int Operations, int Holds, int DiscountApprovals = 0)
    {
        public static readonly Counters None = new(0, 0, 0, 0);
    }

    public async Task<Counters> GetAsync(Actor actor, CancellationToken ct = default)
    {
        // بنود الحسابات لا تُعرض إلا لمن يملك ViewTreasury، فلا نحسب لها شيئًا لغيره.
        if (!Permissions.Has(actor.Role, Capability.ViewTreasury)) return Counters.None;
        var approvals = 0;
        var cancellations = 0;
        var operations = 0;
        var holds = 0;
        try { approvals = (await _approvals.ListAsync(actor, "awaiting", ct)).Counters.AwaitingMe; } catch { }
        try
        {
            var c = (await _cancellations.ListAsync(actor, "approval", ct)).Counters;
            cancellations = c.AwaitingApproval + c.AwaitingPayout;
        }
        catch { }
        try { operations = (await _operations.TodayAsync(actor, null, ct)).Indicators.NeedsDecision; } catch { }
        try { holds = await ActiveHoldsAsync(actor, ct); } catch { }
        // موافقات الخصم المعلّقة — للمدير والمالك (عدّاد في القائمة الجانبية).
        var discounts = 0;
        try { discounts = await new DiscountApprovalService(_db, new AuditService(_db, _clock), _clock).PendingCountAsync(ct); } catch { }
        return new Counters(approvals, cancellations, operations, holds, discounts);
    }

    /// <summary>عدد الحجوزات المؤقتة السارية الآن (لم تُحرَّر ولم تنتهِ مدتها) في مكاتب المستخدم.</summary>
    public async Task<int> ActiveHoldsAsync(Actor actor, CancellationToken ct = default)
    {
        await _holds.EnsureTableAsync(ct);
        var now = _clock.UtcNow;
        var rows = new List<(string Expires, int OfficeId)>();
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT h.ExpiresAtUtc, t.OfficeId FROM TicketHolds h JOIN Trips t ON t.Id = h.TripId WHERE h.Released = 0";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r.IsDBNull(0)) continue;
            rows.Add((r.GetString(0), r.IsDBNull(1) ? 0 : r.GetInt32(1)));
        }
        var mineOffice = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        return rows.Count(x => (mineOffice is null || x.OfficeId == mineOffice) &&
            DateTime.TryParse(x.Expires, out var exp) && exp > now);
    }
}
