namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة هـ: كم كيلومتر بين كل صيانة — من سجل الصيانة نفسه (العداد عند كل صيانة)،
/// لا من رقم مخترع. يعطي متوسط المسافة بين صيانة وأخرى، وآخر مسافة مقيسة.
/// </summary>
public static class MaintenanceInterval
{
    public sealed record Row(int Services, int? AvgKm, int? LastKm);

    public static Row Compute(IEnumerable<Domain.BusMaintenance> records)
    {
        var withKm = records.Where(r => r.OdometerKm is > 0)
            .OrderBy(r => r.Date).ThenBy(r => r.Id)
            .Select(r => r.OdometerKm!.Value).ToList();
        if (withKm.Count < 2) return new Row(withKm.Count, null, null);
        var diffs = new List<int>();
        for (var i = 1; i < withKm.Count; i++)
        {
            var d = withKm[i] - withKm[i - 1];
            if (d > 0) diffs.Add(d);   // عدّاد رجع للخلف = سجل خاطئ، لا يُدخل
        }
        if (diffs.Count == 0) return new Row(withKm.Count, null, null);
        return new Row(withKm.Count, (int)Math.Round(diffs.Average()), diffs[^1]);
    }
}
