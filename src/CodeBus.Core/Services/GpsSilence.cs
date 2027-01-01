using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// تنبيه صمت الجهاز (أمر المالك ٣٠ ديسمبر: «شوف حل حتى لا ينقطع أبدًا»).
/// القاعدة: رحلة داخل نافذتها (١٥ دقيقة قبل القيام ← ١٥ دقيقة بعد الوصول) وحافلتها مربوطة بجهاز،
/// ولم تُرسل إشارة منذ أكثر من ٢٠ دقيقة ⇒ تنبيه واحد لهذه الرحلة، لا يتكرر.
/// المنطق خالص بلا قاعدة ولا شبكة، فيمكن اختباره وحده.
/// </summary>
public static class GpsSilence
{
    public sealed record Alert(
        int TripId, string TripLabel, string BusNumber, string DeviceName,
        DateTime? LastSignalUtc, int MinutesSilent, string? DriverName, string? DriverPhone);

    public const int DefaultSilentMinutes = 20;
    private const int BeforeMinutes = 15;
    private const int AfterMinutes = 15;

    public static bool InWindow(Trip t, DateTime nowUtc)
        => nowUtc >= t.DepartureAtUtc.AddMinutes(-BeforeMinutes)
           && nowUtc <= t.ArrivalAtUtc.AddMinutes(AfterMinutes);

    public static List<Alert> Evaluate(IEnumerable<Trip> trips, IEnumerable<TrackingDevice> devices,
                                       DateTime nowUtc, int silentMinutes = DefaultSilentMinutes)
    {
        var byBus = devices.Where(d => d.IsActive && !string.IsNullOrWhiteSpace(d.BusNumber))
                           .GroupBy(d => (d.BusNumber ?? "").Trim())
                           .ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.LastSyncUtc).First());
        var list = new List<Alert>();
        var seen = new HashSet<int>();
        foreach (var t in trips)
        {
            if (!InWindow(t, nowUtc)) continue;
            var bus = (t.BusNumber ?? "").Trim();
            if (bus.Length == 0 || !byBus.TryGetValue(bus, out var dev)) continue;
            if (!seen.Add(t.Id)) continue;
            var silent = dev.GpsTimeUtc is null
                ? int.MaxValue
                : (int)Math.Max(0, (nowUtc - dev.GpsTimeUtc.Value).TotalMinutes);
            if (silent <= silentMinutes) continue;
            var label = (string.IsNullOrWhiteSpace(t.OriginCity) || string.IsNullOrWhiteSpace(t.DestinationCity))
                ? (string.IsNullOrWhiteSpace(t.Code) ? ("رحلة #" + t.Id) : t.Code)
                : t.OriginCity + " ← " + t.DestinationCity;
            list.Add(new Alert(t.Id, label, bus,
                string.IsNullOrWhiteSpace(dev.Label) ? ("جهاز " + bus) : dev.Label,
                dev.GpsTimeUtc, silent, t.Driver?.FullName, t.Driver?.Phone));
        }
        return list.OrderByDescending(a => a.MinutesSilent).ToList();
    }

    /// <summary>نص واتساب جاهز للسائق — بلغة واضحة بلا أرقام داخلية.</summary>
    public static string DriverMessage(Alert a, DateTime nowUtc)
    {
        var last = a.LastSignalUtc is null
            ? "لم تُصلنا أي إشارة من الجهاز في هذه الرحلة"
            : "آخر إشارة وصلتنا " + Fmt.DateTime12(a.LastSignalUtc.Value) + " (" + a.MinutesSilent + " دقيقة)";
        return "تحية طيبة، جهاز التتبّع في حافلة " + a.BusNumber + " لم يُرسل موقعه. " + last
             + ". برجاء التأكد من توصيل الجهاز بالكهرباء وعدم تغطيته، وإبلاغ المكتب فورًا.";
    }
}
