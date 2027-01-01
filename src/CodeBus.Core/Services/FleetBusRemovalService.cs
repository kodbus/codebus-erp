using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// حذف حافلة بأمر المالك (٢٩ ديسمبر): تُفحص أولًا كل سجلاتها.
/// خالية تمامًا ⇒ حذف حقيقي بسطر تدقيق. عليها أي سجل ⇒ لا حذف، تُوقَف (غير نشطة) ويُعاد عدّ ما عليها.
/// لا يُحذف سجل تابع في أي حال.
/// </summary>
public sealed class FleetBusRemovalService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public FleetBusRemovalService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    public sealed record Footprint(int Trips, int Tickets, int FuelLogs, int Maintenance, int BusMaintenance,
        int PreTripChecks, int PreventivePlans, int Tires, int FleetDocuments, int Accidents, int InsurancePolicies,
        int RenewalRequests, int Expenses, int PetroAppFills, int TripSchedules, int LostItems, int OfficeMessages)
    {
        public int Total => Trips + Tickets + FuelLogs + Maintenance + BusMaintenance + PreTripChecks + PreventivePlans
            + Tires + FleetDocuments + Accidents + InsurancePolicies + RenewalRequests + Expenses + PetroAppFills
            + TripSchedules + LostItems + OfficeMessages;
        public string Summary => $"رحلات {Trips} · تذاكر {Tickets} · تعبئات {FuelLogs} · صيانة {Maintenance + BusMaintenance} · " +
            $"فحص قبل الرحلة {PreTripChecks} · خطط وقائية {PreventivePlans} · إطارات {Tires} · مستندات {FleetDocuments} · " +
            $"حوادث {Accidents} · تأمين {InsurancePolicies} · تجديدات {RenewalRequests} · مصروفات {Expenses} · " +
            $"تعبئات بتروآب {PetroAppFills} · جداول {TripSchedules} · مفقودات {LostItems} · رسائل مكاتب {OfficeMessages}";
    }

    public sealed record RemovalResult(string BusNumber, string Plate, bool Deleted, bool Deactivated, Footprint Footprint);

    public async Task<Footprint> FootprintAsync(int busId, CancellationToken ct = default)
    {
        var tripIds = await _db.Trips.Where(t => t.BusId == busId).Select(t => t.Id).ToListAsync(ct);
        return new Footprint(
            Trips: tripIds.Count,
            Tickets: tripIds.Count == 0 ? 0 : await _db.Tickets.CountAsync(t => tripIds.Contains(t.TripId), ct),
            FuelLogs: await _db.FuelLogs.CountAsync(f => f.BusId == busId, ct),
            Maintenance: await _db.MaintenanceTickets.CountAsync(m => m.BusId == busId, ct),
            BusMaintenance: await _db.BusMaintenances.CountAsync(m => m.BusId == busId, ct),
            PreTripChecks: await _db.PreTripChecks.CountAsync(p => p.BusId == busId, ct),
            PreventivePlans: await _db.PreventivePlans.CountAsync(p => p.BusId == busId, ct),
            Tires: await _db.Tires.CountAsync(t => t.BusId == busId, ct),
            FleetDocuments: 0,   // مستندات الأسطول لا تحمل BusId
            Accidents: await _db.FleetAccidents.CountAsync(a => a.BusId == busId, ct),
            InsurancePolicies: await _db.FleetInsurancePolicies.CountAsync(p => p.BusId == busId, ct),
            RenewalRequests: await _db.FleetRenewalRequests.CountAsync(r => r.BusId == busId, ct),
            Expenses: await _db.Expenses.CountAsync(e => e.BusId == busId, ct),
            PetroAppFills: await _db.PetroAppFills.CountAsync(p => p.BusId == busId, ct),
            TripSchedules: await _db.TripSchedules.CountAsync(s => s.BusId == busId, ct),
            LostItems: await _db.LostItems.CountAsync(l => l.BusId == busId, ct),
            OfficeMessages: await _db.OfficeMessages.CountAsync(m => m.BusId == busId, ct));
    }

    public async Task<OperationResult<RemovalResult>> RemoveAsync(Actor actor, int busId, string? reason, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<RemovalResult>.Fail("حذف حافلة من صلاحية المالك وحده.", "forbidden");
        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<RemovalResult>.Fail("لا حافلة بهذا الرقم.", "not_found");

        var fp = await FootprintAsync(busId, ct);
        var why = string.IsNullOrWhiteSpace(reason) ? "أمر المالك: ليست تبع كود باص" : reason!.Trim();

        if (fp.Total > 0)
        {
            bus.IsActive = false;
            _audit.Log(actor, "إيقاف حافلة (عليها سجلات — لا حذف)", "Bus", bus.Id.ToString(),
                $"حافلة {bus.Number} ({bus.PlateNumber}) — {fp.Summary} — {why}");
            await _db.SaveChangesAsync(ct);
            return OperationResult<RemovalResult>.Ok(new RemovalResult(bus.Number, bus.PlateNumber, false, true, fp));
        }

        _audit.Log(actor, "حذف حافلة فارغة", "Bus", bus.Id.ToString(),
            $"حافلة {bus.Number} ({bus.PlateNumber}) — بلا أي سجل — {why}");
        await _db.SaveChangesAsync(ct);

        // الحذف الحقيقي مسموح هنا وحده: الحافلة خالية تمامًا وأمر المالك صريح.
        _db.AllowHardDelete = true;
        try
        {
            _db.Buses.Remove(bus);
            await _db.SaveChangesAsync(ct);
        }
        finally { _db.AllowHardDelete = false; }

        return OperationResult<RemovalResult>.Ok(new RemovalResult(bus.Number, bus.PlateNumber, true, false, fp));
    }
}
