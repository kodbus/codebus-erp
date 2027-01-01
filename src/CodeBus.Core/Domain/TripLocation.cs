namespace CodeBus.Core.Domain;

/// <summary>
/// آخر موقع مشارَك لرحلة من هاتف السائق. صف واحد لكل رحلة يُحدَّث،
/// ويُعلَّم «متوقف» عند إيقاف المشاركة. الموقع قد يكون قديمًا، فتظهر حالته صريحة.
/// </summary>
public class TripLocation
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int OfficeId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? AccuracyMeters { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public bool IsSharing { get; set; }
    public int UserId { get; set; }
    public DateTime? StoppedAtUtc { get; set; }

    /// <summary>الموقع يُعدّ قديمًا إذا مرّت عليه خمس دقائق بلا تحديث.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);
}
