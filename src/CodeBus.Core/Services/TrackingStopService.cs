using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// فكرة المالك ٥ (٢٨ ديسمبر): تقرير التوقفات — أين وقفت الحافلة وكم دقيقة.
/// لا يخترع بيانات: يقرأ عيّنات الموقع التي حُفظت أثناء المزامنة، ويستنتج التوقف من سكون الموقع
/// (نفس النقطة تقريبًا) وسرعة صفرية لمدة تتجاوز الحد. ومقارنتها بالمحطات المعلنة تحتاج إحداثيات المحطة،
/// وهي غير مسجّلة في بيانات المحطات اليوم — تُذكر المسافة إلى أقرب محطة معلنة إن توفّرت إحداثياتها.
/// قراءة فقط: لا كتابة ولا تعديل.
/// </summary>
public static class TrackingStopService
{
    public const int DefaultMinMinutes = 5;
    public const int DefaultRadiusMeters = 150;

    public sealed record Stop(DateTime FromUtc, DateTime ToUtc, double Lat, double Lon, int Minutes, double? DistanceFromStartKm);

    /// <summary>مسافة تقريبية بالمتر بين نقطتين (هافرساين) — كافية للحكم على السكون.</summary>
    public static double Meters(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371000;
        static double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Sqrt(a));
    }

    /// <summary>
    /// يستنتج التوقفات من عيّنات مرتّبة زمنيًا: تتابع عيّنات داخل نصف قطر السكون وبسرعة ≤ ٣ كم/س،
    /// مدته ≥ الحد الأدنى. العيّنة المتحركة تقطع التتابع.
    /// </summary>
    public static IReadOnlyList<Stop> ComputeStops(IEnumerable<(DateTime AtUtc, double Lat, double Lon, int? Speed)> samples,
        int minMinutes = DefaultMinMinutes, int radiusMeters = DefaultRadiusMeters)
    {
        var list = samples.OrderBy(s => s.AtUtc).ToList();
        var stops = new List<Stop>();
        var i = 0;
        while (i < list.Count)
        {
            var s = list[i];
            if (s.Speed is int sp && sp > 3) { i++; continue; }
            var j = i + 1;
            while (j < list.Count)
            {
                var n = list[j];
                if (n.Speed is int sp2 && sp2 > 3) break;
                if (Meters(s.Lat, s.Lon, n.Lat, n.Lon) > radiusMeters) break;
                j++;
            }
            var last = list[Math.Max(i, j - 1)];
            var minutes = (int)Math.Round((last.AtUtc - s.AtUtc).TotalMinutes);
            if (minutes >= minMinutes)
                stops.Add(new Stop(s.AtUtc, last.AtUtc, s.Lat, s.Lon, minutes, null));
            i = Math.Max(j, i + 1);
        }
        return stops;
    }
}
