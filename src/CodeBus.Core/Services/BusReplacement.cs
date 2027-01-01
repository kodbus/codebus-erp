namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة هـ: اقتراح حافلة بديلة عند التعطل — من الأسطول المتاح فعلًا:
/// نفس المكتب، غير متوقفة، ومقاعدها تكفي مقاعد المعطلة. لا اقتراح من مكتب آخر.
/// </summary>
public static class BusReplacement
{
    public sealed record Candidate(int BusId, string BusNumber, int SeatCapacity);

    public static IReadOnlyList<Candidate> Suggest(int downBusId, int officeId, int seatsNeeded,
        IEnumerable<Domain.Bus> fleet, IReadOnlyCollection<int> downBusIds, int take = 3)
        => fleet
            .Where(b => b.IsActive && b.Id != downBusId && b.OfficeId == officeId && !downBusIds.Contains(b.Id))
            .Where(b => b.SeatCapacity >= seatsNeeded)
            .OrderBy(b => b.SeatCapacity)
            .ThenBy(b => b.Number)
            .Take(Math.Max(1, take))
            .Select(b => new Candidate(b.Id, b.Number, b.SeatCapacity))
            .ToList();
}
