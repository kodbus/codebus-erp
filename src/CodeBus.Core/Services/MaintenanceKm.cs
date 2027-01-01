namespace CodeBus.Core.Services;

/// <summary>
/// صيانة بالكيلومتر (فكرة المالك): موعد الصيانة القادم لكل حافلة من عدّادها،
/// والتنبيه يسبق الموعد لا يلحقه. الحد = المسافة بين صيانتين (إعداد fleet.kmAlert).
/// </summary>
public static class MaintenanceKm
{
    public enum State { Unknown, Ok, DueSoon, Overdue }

    public sealed record Result(State State, int SinceKm, int LeftKm, int WarnKm);

    /// <summary>مسافة التحذير المبكر: ١٠٪ من الحد وبحد أدنى ٥٠٠ كم.</summary>
    public static int WarnAt(int limit) => Math.Max(500, Math.Max(0, limit) / 10);

    public static Result Evaluate(int? odometerKm, int? kmLastMaintenance, int limit)
    {
        var km = odometerKm ?? 0;
        var last = kmLastMaintenance ?? 0;
        var cap = limit > 0 ? limit : 5000;
        if (km <= 0) return new Result(State.Unknown, 0, cap, WarnAt(cap));
        var since = km - last;
        var left = cap - since;
        var warn = WarnAt(cap);
        if (left <= 0) return new Result(State.Overdue, since, left, warn);
        if (left <= warn) return new Result(State.DueSoon, since, left, warn);
        return new Result(State.Ok, since, left, warn);
    }
}
