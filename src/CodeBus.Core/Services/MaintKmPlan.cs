namespace CodeBus.Core.Services;

/// <summary>
/// أمر المالك ٢٨ ديسمبر (٣:٣٩ م): «إجراءات الصيانة» تُحسب من قراءات العدّاد لا من الأيام وحدها.
/// القادم بالكيلومترات = قراءة العدّاد عند آخر صيانة لهذا النوع + المدة، ويُقارن بالموعد بالأيام ويُؤخذ الأسبق،
/// والحالة تكتب السبب. ولا رقم يُخترع: قراءة غائبة أو صفر ⇒ يبقى الحساب بالأيام ويُكتب ذلك صراحةً.
/// </summary>
public static class MaintKmPlan
{
    public const string NoKmInterval = "بالأيام — لا مدة بالكيلومترات لهذا النوع";
    public const string NoReading = "بالأيام — لا قراءة عدّاد";
    public const string LateKm = "متأخر بالكيلومترات";
    public const string LateDays = "متأخر بالأيام";
    public const string LateBoth = "متأخر بالكيلومترات والأيام";
    public const string Ok = "سليم";

    public sealed record BusKm(int BusId, string Number, int? CurrentKm, int? ServiceKm);

    public sealed record Row(string Reason, string? BusNumber, int? CurrentKm, int? NextKm, int? KmLeft)
    {
        public bool KmBasisDays => Reason is NoKmInterval or NoReading;
    }

    public static Row Compute(int? kmInterval, IReadOnlyCollection<BusKm> buses, int? daysLeft)
    {
        if (kmInterval is not > 0) return new Row(NoKmInterval, null, null, null, null);
        var scored = buses
            .Where(b => b.CurrentKm is > 0 && b.ServiceKm is > 0)
            .Select(b => { var next = b.ServiceKm!.Value + kmInterval.Value; return (Bus: b, Next: next, Left: next - b.CurrentKm!.Value); })
            .OrderBy(x => x.Left).ThenBy(x => x.Bus.Number, StringComparer.Ordinal)
            .ToList();
        if (scored.Count == 0) return new Row(NoReading, null, null, null, null);
        var lead = scored[0];
        var kmLate = lead.Left < 0;
        var dayLate = daysLeft is < 0;
        var reason = kmLate && dayLate ? LateBoth : kmLate ? LateKm : dayLate ? LateDays : Ok;
        return new Row(reason, lead.Bus.Number, lead.Bus.CurrentKm, lead.Next, lead.Left);
    }
}
