using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodeBus.Core.Services;

/// <summary>
/// مزوّد القراءة الثاني: واجهة موقع eTrack الداخلية (غير موثّقة، كلها GET قراءة).
/// **لا استدعاء كتابة ولا أمر جهاز إطلاقًا** — لا أوامر أجهزة ولا سياج جغرافي ولا أي تعديل.
/// قد تتغيّر بلا إشعار؛ تُستخدم فقط حين يُرفض الـAPI الرسمي.
/// </summary>
public class ETrackInternalClient
{
    private const string BaseUrl = "https://etrack.vip";
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly HttpClient _http;
    private readonly string _base;

    private readonly System.Net.CookieContainer? _cookies;
    private HttpClient? _httpRead;

    /// <summary>تشخيص غير سرّي لآخر محاولة دخول: الحالة، أسماء الكوكيز، نوع المحتوى، طول الجسم.
    /// لا يحمل قيمة توكن ولا كلمة مرور — تُعمّى أي سلسلة طويلة.</summary>
    public string? LastDiagnostic { get; private set; }

    public ETrackInternalClient(HttpClient? http = null, string? baseUrl = null)
    {
        if (http is null)
        {
            // الجلسة تعيش في كوكي اسمه token يصل مع ردّ الدخول — نحفظه ونرسله مع كل طلب.
            _cookies = new System.Net.CookieContainer();
            var loginHandler = new HttpClientHandler { CookieContainer = _cookies, UseCookies = true };
            _http = new HttpClient(loginHandler) { Timeout = TimeSpan.FromSeconds(25) };
            // القراءة بلا كوكيز إطلاقًا (كما سُجّل من المتصفح: credentials omit) — التوكن وحده يكفي.
            _httpRead = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(25) };
        }
        else { _http = http; _httpRead = http; }
        _base = (baseUrl ?? BaseUrl).TrimEnd('/');
    }

    /// <summary>md5 hex (32 حرفًا صغيرًا) لكلمة المرور — هي وحدها ما يُرسل، لا النص الصريح.</summary>
    public static string Md5Hex(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public async Task<ETrackResult<string>> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        // كما سُجّل من المتصفح: POST بجسم فارغ وكل المعاملات في الرابط، وترويسات AJAX —
        // وهذه الترويسات هي التي تجعل الردّ يضبط كوكي token.
        var url = $"{_base}/LoginService?method=login&username={Uri.EscapeDataString(username)}&passwd={Md5Hex(password)}&logintype=webcustomer&_t={NowMs()}&tzOffset=7200";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(string.Empty, Encoding.UTF8) };
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            req.Headers.TryAddWithoutValidation("Accept", "application/json, text/javascript, */*; q=0.01");
            req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/159.0.0.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Referer", "https://etrack.vip/");
            req.Headers.TryAddWithoutValidation("Origin", "https://etrack.vip");
            req.Headers.TryAddWithoutValidation("Accept-Language", "ar,en;q=0.9");

            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            var cookieNames = resp.Headers.TryGetValues("Set-Cookie", out var sc)
                ? string.Join("،", sc.Select(x => x.Split(';')[0].Split('=')[0]))
                : "لا شيء في الترويسات";
            var jarNames = _cookies is null ? "لا حاوية" : string.Join("،", _cookies.GetCookies(new Uri(_base)).Select(x => x.Name));
            LastDiagnostic = $"حالة {(int)resp.StatusCode} · type={(resp.Content.Headers.ContentType?.MediaType ?? "—")} · طول الجسم {body.Length} · كوكيز الترويسة [{cookieNames}] · كوكيز الحاوية [{jarNames}] · أول ١٦٠ حرفًا: {Mask(body)}";
            var token = ReadTokenCookie(resp) ?? (_cookies?.GetCookies(new Uri(_base))["token"]?.Value);
            if (string.IsNullOrWhiteSpace(token))
            {
                try
                {
                    using var doc0 = JsonDocument.Parse(body);
                    var err0 = doc0.RootElement.TryGetProperty("errorcode", out var e0) && e0.TryGetInt32(out var ei0) ? ei0 : -1;
                    if (err0 != 0) return ETrackResult<string>.Fail(err0, "دخول مرفوض");
                    token = FindToken(doc0.RootElement);
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(token)) return ETrackResult<string>.Fail(-1, "لم يصل كوكي token في ردّ الدخول.");

            // تثبيت الجلسة (لا يضبط التوكن — ردّ الدخول هو الذي يضبطه)
            try { await _http.GetAsync($"{_base}/SystemService?method=wc&token={Uri.EscapeDataString(token!)}&callback=cb&_t={NowMs()}", ct); } catch { }
            return ETrackResult<string>.Ok(token!);
        }
        catch (Exception) { return ETrackResult<string>.Fail(-1, "تعذّر الدخول للواجهة الداخلية (شبكة أو شهادة) — التفاصيل في سجل الخادم."); }
    }

    public async Task<ETrackResult<List<ETrackInternalDevice>>> MyDevicesAsync(string token, string customerId, CancellationToken ct = default)
    {
        var url = $"{_base}/DataService?method=mydevices&customerid={Uri.EscapeDataString(customerId)}&devicename=&imei=&start=0&count=15&token={Uri.EscapeDataString(token)}&_t={NowMs()}";
        var (ok, err, root) = await GetJsonAsync(url, ct);
        if (!ok) return ETrackResult<List<ETrackInternalDevice>>.Fail(-1, err!);
        var list = new List<ETrackInternalDevice>();
        if (root.TryGetProperty("records", out var recs) && recs.ValueKind == JsonValueKind.Array)
            foreach (var r in recs.EnumerateArray())
                list.Add(new ETrackInternalDevice(
                    Str(r, "id"), Str(r, "name"), Str(r, "imei"), Str(r, "devicetype"), Str(r, "simcard"), Str(r, "carnum")));
        return ETrackResult<List<ETrackInternalDevice>>.Ok(list);
    }

    /// <summary>الحالة الحية: مصفوفات مرقّمة 0=deviceid · 1=gpstime · 4=lng · 5=lat · 6=speed · 7=course · 8=status · 9=fuel · 11=acc · 16=externalpower · 17=battery.</summary>
    public async Task<ETrackResult<List<ETrackInternalPosition>>> MonitorAsync(string token, string customerId, CancellationToken ct = default)
    {
        var url = $"{_base}/LocationService?method=monitor&customerid={Uri.EscapeDataString(customerId)}&token={Uri.EscapeDataString(token)}&_t={NowMs()}";
        var (ok, err, root, status, len, head) = await GetJsonAsyncDiag(url, ct);
        var keyNames = "";
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("key", out var kk) && kk.ValueKind == JsonValueKind.Object)
            keyNames = string.Join("،", kk.EnumerateObject().Select(x => x.Name));
        LastDiagnostic = $"monitor: حالة {status} · طول {len} · طول التوكن {token.Length} · حقول key [{keyNames}] · أول ٢٠٠: {head}";
        if (!ok) return ETrackResult<List<ETrackInternalPosition>>.Fail(-1, err!);
        var list = new List<ETrackInternalPosition>();
        // خريطة المفاتيح قد تأتي على مستوى الرد كله لا داخل كل سجل.
        var rootMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("key", out var rk) && rk.ValueKind == JsonValueKind.Object)
            foreach (var kv in rk.EnumerateObject())
                if (kv.Value.TryGetInt32(out var ri)) rootMap[kv.Name] = ri;
        if (root.TryGetProperty("records", out var recs) && recs.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in recs.EnumerateArray())
            {
                // الرد ليس كائنات بأسماء: مفاتيحه أرقام نصية، ومعها خريطة key تشرح كل رقم.
                var map = new Dictionary<string, int>(rootMap, StringComparer.OrdinalIgnoreCase);
                if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.Object)
                    foreach (var kv in k.EnumerateObject())
                        if (kv.Value.TryGetInt32(out var idx)) map[kv.Name] = idx;

                // الفهارس الموثّقة للمصفوفة المرقّمة (تُستخدم إن لم تصل خريطة key)
                var defaults = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["deviceid"] = 0, ["gpstime"] = 1, ["lng"] = 4, ["lat"] = 5, ["speed"] = 6,
                    ["course"] = 7, ["status"] = 8, ["fuel"] = 9, ["accstatus"] = 11,
                    ["externalpower"] = 16, ["battery"] = 17
                };

                string? Field(string name)
                {
                    if (r.ValueKind == JsonValueKind.Array)
                    {
                        var a = r.EnumerateArray().ToList();
                        var i = map.TryGetValue(name, out var mi) ? mi : (defaults.TryGetValue(name, out var di) ? di : -1);
                        if (i >= 0 && i < a.Count) return a[i].ValueKind == JsonValueKind.Null ? null : a[i].ToString();
                        return null;
                    }
                    if (map.TryGetValue(name, out var idx2))
                    {
                        foreach (var kv in r.EnumerateObject())
                            if (kv.Name == idx2.ToString() && kv.Value.ValueKind != JsonValueKind.Null) return kv.Value.ToString();
                    }
                    // احتياط: الاسم نفسه كمفتاح
                    foreach (var kv in r.EnumerateObject())
                        if (kv.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && kv.Value.ValueKind != JsonValueKind.Null) return kv.Value.ToString();
                    return null;
                }
                double? Num(string n) => double.TryParse(Field(n), out var d) ? d : null;
                long? Lng(string n) => long.TryParse(Field(n), out var l) ? l : null;
                var gpstime = Lng("gpstime") ?? Lng("gpsTime");
                list.Add(new ETrackInternalPosition(
                    DeviceId: Field("deviceid") ?? Field("device_id") ?? Field("id") ?? "",
                    GpsTimeUtc: gpstime is > 0 ? (gpstime.Value > 1_000_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(gpstime.Value) : DateTimeOffset.FromUnixTimeSeconds(gpstime.Value)).UtcDateTime : null,
                    Longitude: Num("lng") ?? Num("longitude"), Latitude: Num("lat") ?? Num("latitude"),
                    SpeedKmh: (int?)(Num("speed") ?? Num("speedkmh")), Course: (int?)Num("course"),
                    Status: Field("status"), AccStatus: (int?)Num("accstatus"),
                    BatteryText: Field("battery"), ExternalPower: Field("externalpower"), FuelText: Field("fuel"),
                    MileageText: Field("mileage") ?? Field("totalmileage") ?? Field("total_mileage")));
            }
        }
        return ETrackResult<List<ETrackInternalPosition>>.Ok(list);
    }

    /// <summary>المسافة اليومية (كم) — من الـGPS لا من عدّاد السيارة.</summary>
    public async Task<ETrackResult<Dictionary<string, double>>> CustomerRunstatAsync(string token, string customerId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        var b = new DateTimeOffset(fromUtc).ToUnixTimeMilliseconds();
        var e = new DateTimeOffset(toUtc).ToUnixTimeMilliseconds();
        var url = $"{_base}/StatService?method=customerRunstat&customerid={Uri.EscapeDataString(customerId)}&begintime={b}&endtime={e}&type=1&token={Uri.EscapeDataString(token)}&_t={NowMs()}";
        var (ok, err, root) = await GetJsonAsync(url, ct);
        LastDiagnostic = $"runstat: {(ok ? "ok" : "خطأ " + err)} · طول {(ok ? root.GetRawText().Length : 0)} · أول ١٦٠: {Mask(ok ? root.GetRawText() : "")}";
        if (!ok) return ETrackResult<Dictionary<string, double>>.Fail(-1, err!);
        var map = new Dictionary<string, double>();
        if (root.TryGetProperty("records", out var recs) && recs.ValueKind == JsonValueKind.Array)
            foreach (var r in recs.EnumerateArray())
            {
                var id = Str(r, "device_id") ?? Str(r, "deviceid");
                var km = r.TryGetProperty("mileage", out var mv) && double.TryParse(mv.ToString(), out var k) ? k : (double?)null;
                if (id is not null && km is not null) map[id] = km.Value;
            }
        return ETrackResult<Dictionary<string, double>>.Ok(map);
    }

    private static string Mask(string text)
    {
        var t = text.Length > 160 ? text[..160] : text;
        return System.Text.RegularExpressions.Regex.Replace(t, "[A-Za-z0-9]{20,}", "<محجوب>");
    }

    private static string? ReadTokenCookie(HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("Set-Cookie", out var values)) return null;
        foreach (var raw in values)
        {
            var first = raw.Split(';')[0].Trim();
            var eq = first.IndexOf('=');
            if (eq <= 0) continue;
            var name = first[..eq].Trim();
            var value = first[(eq + 1)..].Trim();
            if (name.Equals("token", StringComparison.OrdinalIgnoreCase) && value.Length > 0) return value;
        }
        return null;
    }

    private static string? FindToken(JsonElement root)
    {
        // البحث في كل أعماق الرد: أولًا مفتاح معروف، وإلا أي سلسلة بطول التوكن المعلن (٧٢ حرفًا).
        var byKey = FindByKey(root, 0);
        return !string.IsNullOrWhiteSpace(byKey) ? byKey : FindLongString(root, 0);
    }

    private static string? FindByKey(JsonElement e, int depth)
    {
        if (depth > 4) return null;
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String &&
                    (p.Name.Equals("token", StringComparison.OrdinalIgnoreCase) ||
                     p.Name.Equals("access_token", StringComparison.OrdinalIgnoreCase) ||
                     p.Name.Equals("accessToken", StringComparison.OrdinalIgnoreCase)))
                    return p.Value.GetString();
            foreach (var p in e.EnumerateObject())
            {
                var nested = FindByKey(p.Value, depth + 1);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
        }
        return null;
    }

    private static string? FindLongString(JsonElement e, int depth)
    {
        if (depth > 4) return null;
        if (e.ValueKind == JsonValueKind.String)
        {
            var v = e.GetString();
            if (v is { Length: >= 60 and <= 80 } && v.All(char.IsLetterOrDigit)) return v;
            return null;
        }
        if (e.ValueKind == JsonValueKind.Object || e.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in e.EnumerateObject().Select(p => p.Value).DefaultIfEmpty().Where(x => x.ValueKind != JsonValueKind.Undefined))
            {
                var found = FindLongString(child, depth + 1);
                if (found is not null) return found;
            }
            if (e.ValueKind == JsonValueKind.Array)
                foreach (var child in e.EnumerateArray())
                {
                    var found = FindLongString(child, depth + 1);
                    if (found is not null) return found;
                }
        }
        return null;
    }

    private async Task<(bool ok, string? error, JsonElement root, int status, int length, string head)> GetJsonAsyncDiag(string url, CancellationToken ct)
    {
        try
        {
            // eTrack يرفض أي طلب بلا Referer من موقعه (يردّ 200 و{"errorcode":0} بطول ١٥ بايت).
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Referer", "https://etrack.vip/");
            req.Headers.TryAddWithoutValidation("Origin", "https://etrack.vip/");
            using var resp = await (_httpRead ?? _http).SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement.Clone();
            if (root.TryGetProperty("errorcode", out var e) && e.TryGetInt32(out var ec) && ec != 0)
                return (false, $"errorcode {ec}", root, (int)resp.StatusCode, body.Length, Mask(body));
            return (true, null, root, (int)resp.StatusCode, body.Length, Mask(body));
        }
        catch (Exception) { return (false, "تعذّرت قراءة الواجهة الداخلية (شبكة أو شهادة).", default, 0, 0, ""); }
    }

    private async Task<(bool ok, string? error, JsonElement root)> GetJsonAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Referer", "https://etrack.vip/");
            req.Headers.TryAddWithoutValidation("Origin", "https://etrack.vip/");
            using var resp = await (_httpRead ?? _http).SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement.Clone();
            if (root.TryGetProperty("errorcode", out var e) && e.TryGetInt32(out var ec) && ec != 0)
                return (false, $"errorcode {ec}", root);
            return (true, null, root);
        }
        catch (Exception) { return (false, "تعذّرت قراءة الواجهة الداخلية (شبكة أو شهادة).", default); }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : null;
}

public record ETrackInternalDevice(string? Id, string? Name, string? Imei, string? DeviceType, string? SimCard, string? CarNumber);
public record ETrackInternalPosition(string DeviceId, DateTime? GpsTimeUtc, double? Longitude, double? Latitude,
    int? SpeedKmh, int? Course, string? Status, int? AccStatus, string? BatteryText, string? ExternalPower, string? FuelText,
    string? MileageText = null);
