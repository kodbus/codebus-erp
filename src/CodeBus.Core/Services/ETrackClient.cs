using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodeBus.Core.Services;

/// <summary>
/// عميل OPEN API لـ eTrack (https://etrack.vip/api.jsp): التوكن بتوقيع md5(md5(password)+time)،
/// صالح ساعتين وكل توكن جديد يُبطل القديم — لذا نجدّده كل ٩٠ دقيقة كما يوصي الدليل.
/// قراءة فقط: authorization · track · device/list · mileage. لا أوامر كتابة إلى الأجهزة.
/// </summary>
public class ETrackClient
{
    // api.etrack.vip شهادته لا تطابق اسمه فيفشل TLS من الخادم؛ etrack.vip نفسه يخدم نفس المسارات بشهادة صحيحة (مُختبَر ٢٧ ديسمبر).
    public const string DefaultBaseUrl = "https://etrack.vip";
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public ETrackClient(HttpClient? http = null, string? baseUrl = null)
    {
        _http = http ?? Shared;
        _baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
    }

    /// <summary>md5(md5(password) + time) بحروف صغيرة ٣٢ — كما في الدليل.</summary>
    public static string Sign(string password, long unixTime)
    {
        static string Md5(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        return Md5(Md5(password) + unixTime.ToString());
    }

    public async Task<ETrackResult<string>> AuthorizeAsync(string account, string password, CancellationToken ct = default)
    {
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var url = $"{_baseUrl}/api/authorization?time={time}&account={Uri.EscapeDataString(account)}&signature={Sign(password, time)}";
        var (code, msg, root) = await GetJsonAsync(url, ct);
        if (code != 0) return ETrackResult<string>.Fail(code, msg);
        var token = root.TryGetProperty("record", out var rec) && rec.TryGetProperty("access_token", out var t) ? t.GetString() : null;
        return string.IsNullOrWhiteSpace(token)
            ? ETrackResult<string>.Fail(-1, "لم يصل توكن من eTrack.")
            : ETrackResult<string>.Ok(token!);
    }

    public async Task<ETrackResult<List<ETrackPoint>>> TrackAsync(string accessToken, IEnumerable<string> imeis, CancellationToken ct = default)
    {
        var list = string.Join(",", imeis.Where(x => !string.IsNullOrWhiteSpace(x)).Take(100));
        if (list.Length == 0) return ETrackResult<List<ETrackPoint>>.Ok(new List<ETrackPoint>());
        var url = $"{_baseUrl}/api/track?access_token={Uri.EscapeDataString(accessToken)}&imeis={Uri.EscapeDataString(list)}";
        var (code, msg, root) = await GetJsonAsync(url, ct);
        if (code != 0) return ETrackResult<List<ETrackPoint>>.Fail(code, msg);

        var points = new List<ETrackPoint>();
        if (root.TryGetProperty("record", out var rec) && rec.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in rec.EnumerateArray())
            {
                points.Add(new ETrackPoint(
                    Imei: Str(r, "imei") ?? "",
                    Latitude: Num(r, "latitude"),
                    Longitude: Num(r, "longitude"),
                    SpeedKmh: (int?)Num(r, "speed"),
                    Course: (int?)Num(r, "course"),
                    AccStatus: (int?)Num(r, "accstatus"),
                    Battery: (int?)Num(r, "battery"),
                    DataStatus: (int?)Num(r, "datastatus"),
                    MileageM: (long?)Num(r, "mileage"),
                    TodayMileageM: (long?)Num(r, "todaymileage"),
                    FuelLiters: Str(r, "fuel"),
                    GpsTimeUtc: Unix(r, "gpstime"),
                    HeartTimeUtc: Unix(r, "hearttime")));
            }
        }
        return ETrackResult<List<ETrackPoint>>.Ok(points);
    }

    private async Task<(int code, string message, JsonElement root)> GetJsonAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement.Clone();
            var code = root.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : -1;
            var msg = root.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "";
            return (code, msg, root);
        }
        catch (Exception)
        {
            return (-1, "تعذّر الاتصال بـ eTrack (شبكة أو شهادة).", default);
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetDouble(out var d) ? d : null,
            JsonValueKind.String => double.TryParse(v.GetString(), out var d) ? d : null,
            _ => null
        };
    }

    private static DateTime? Unix(JsonElement e, string name)
    {
        var n = Num(e, name);
        if (n is null or <= 0) return null;
        return DateTimeOffset.FromUnixTimeSeconds((long)n.Value).UtcDateTime;
    }
}

public record ETrackPoint(string Imei, double? Latitude, double? Longitude, int? SpeedKmh, int? Course,
    int? AccStatus, int? Battery, int? DataStatus, long? MileageM, long? TodayMileageM, string? FuelLiters,
    DateTime? GpsTimeUtc, DateTime? HeartTimeUtc);

public class ETrackResult<T>
{
    public bool Succeeded { get; init; }
    public int Code { get; init; }
    public string? Error { get; init; }
    public T? Value { get; init; }
    /// <summary>خطأ صلاحية من eTrack (10007): تُطلب من الشركة إعادة تفعيل الـAPI — لا يُعاد المحاولة صامتًا.</summary>
    public bool IsPermissionError => Code == 10007;

    public static ETrackResult<T> Ok(T value) => new() { Succeeded = true, Value = value };
    public static ETrackResult<T> Fail(int code, string error) => new() { Succeeded = false, Code = code, Error = error };
}
