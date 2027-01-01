namespace CodeBus.Core.Services;

/// <summary>
/// تنبيهات الرئيسية كما في النسخة القديمة (app.html سطر 1158):
/// «⚠️ قارب على الانتهاء: <الوصف> (dd/MM/yyyy)» أو «⛔ منتهي: ...»، والعتبة ٣٠ يومًا من اليوم.
/// الترتيب: رخص الحافلات ثم تأمينها، ثم رخص السائقين، ثم الصيانة القادمة.
/// </summary>
public static class DashboardAlerts
{
    public const int ThresholdDays = 30;

    public sealed record BusRow(int Id, string Number, DateTime? LicenceExpiry, DateTime? InsuranceExpiry);
    public sealed record DriverRow(string FullName, DateTime? LicenceExpiry);
    public sealed record MaintRow(int BusId, DateTime Date, DateTime? NextDate, string Type);

    public static IReadOnlyList<string> Build(
        DateTime todayUtc,
        IReadOnlyList<BusRow> buses,
        IReadOnlyList<DriverRow> drivers,
        IReadOnlyList<MaintRow> maintenance)
    {
        var list = new List<string>();
        var today = todayUtc.Date;
        var limit = today.AddDays(ThresholdDays);

        void Chk(DateTime? date, string text)
        {
            if (date is null) return;
            var d = date.Value.Date;
            if (d > limit) return;
            var head = d < today ? "⛔ منتهي" : "⚠️ قارب على الانتهاء";
            list.Add(head + ": " + text + " (" + Fmt.ToCairo(d).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) + ")");
        }

        foreach (var b in buses)
        {
            Chk(b.LicenceExpiry, "رخصة الحافلة " + b.Number);
            Chk(b.InsuranceExpiry, "تأمين الحافلة " + b.Number);
        }
        foreach (var d in drivers) Chk(d.LicenceExpiry, "رخصة السائق " + d.FullName);

        foreach (var m in maintenance)
        {
            if (m.NextDate is null || m.NextDate.Value.Date > limit) continue;
            // القديمة: تُتجاهل الصيانة إن وُجد سجل أحدث لنفس الحافلة.
            if (maintenance.Any(x => x.BusId == m.BusId && x.Date > m.Date)) continue;
            var plate = buses.FirstOrDefault(b => b.Id == m.BusId)?.Number ?? "";
            Chk(m.NextDate, "صيانة قادمة للحافلة " + plate + " (" + m.Type + ")");
        }
        return list;
    }
}
