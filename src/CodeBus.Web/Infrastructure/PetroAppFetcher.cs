using System.Net;
using System.Text.RegularExpressions;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// جالب فواتير بتروآب: يفتح صفحة الفواتير بجلسة محفوظة (كوكيز) ويقرأ صفوف اليوم.
/// بلا جلسة ترجع البوابة 401 ⇒ يتوقف تلقائيًا ويُسجَّل السبب. لا يخمّن أرقامًا: ما لا يُقرأ لا يُستورد.
/// </summary>
public sealed class PetroAppFetcher
{
    public const string BaseUrl = "https://app.petroappeg.com";
    private readonly HttpClient _http;

    public PetroAppFetcher(HttpClient http) => _http = http;

    public sealed record FetchResult(bool Ok, int Status, string? Error, string? Html, bool NeedsSession);

    /// <summary>
    /// نقطة فواتير الشركة الحقيقية (مُستخرجة من كود البوابة: COMPANY_FUEL_BILLS = "bills").
    /// أمر المالك ٢٨ ديسمبر: نطاق الاستيراد الافتراضي «أمس واليوم» — فلا تفوت فاتورة تُسجَّل بعد منتصف الليل.
    /// التكرار ممنوع أصلًا برقم الفاتورة، فإعادة قراءة أمس لا تُنشئ صفًا ثانيًا.
    /// </summary>
    public string BillsUrl(DateTime cairoDay) => BillsUrl(cairoDay.AddDays(-1), cairoDay);

    public string BillsUrl(DateTime fromCairoDay, DateTime toCairoDay)
        => $"{BaseUrl}/dashboard_api/bills?dates={fromCairoDay:yyyy/MM/dd}-{toCairoDay:yyyy/MM/dd}";

    public Task<FetchResult> FetchAsync(string? token, string? fingerprint, string? cookies, DateTime cairoDay, CancellationToken ct = default)
        => FetchAsync(token, fingerprint, cookies, cairoDay.AddDays(-1), cairoDay, ct);

    public async Task<FetchResult> FetchAsync(string? token, string? fingerprint, string? cookies, DateTime fromCairoDay, DateTime toCairoDay, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new FetchResult(false, 0, "لا جلسة محفوظة للبوابة (رمز الدخول مفقود) — تُدفع الجلسة من المسار الإداري بمفتاح الدفع.", null, true);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BillsUrl(fromCairoDay, toCairoDay));
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            if (!string.IsNullOrWhiteSpace(fingerprint))
                req.Headers.TryAddWithoutValidation("finger-print", fingerprint);
            if (!string.IsNullOrWhiteSpace(cookies))
                req.Headers.TryAddWithoutValidation("Cookie", cookies);
            req.Headers.TryAddWithoutValidation("lang", "en");
            req.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if ((int)res.StatusCode == 401 || (int)res.StatusCode == 403)
                return new FetchResult(false, (int)res.StatusCode, "انتهت جلسة بتروآب — تنتظر تجديد الصباح.", body, true);
            if (!res.IsSuccessStatusCode)
                return new FetchResult(false, (int)res.StatusCode, $"البوابة ردّت {(int)res.StatusCode}.", body, false);
            return new FetchResult(true, (int)res.StatusCode, null, body, false);
        }
        catch (Exception ex)
        {
            return new FetchResult(false, 0, "تعذّر الوصول إلى البوابة: " + ex.Message, null, false);
        }
    }

    /// <summary>
    /// قراءة رد البوابة (JSON) إلى صفوف تعبئات. البوابة لارافيل: البيانات عادةً تحت data، وقد تكون مقسّمة صفحات (data.data).
    /// لا نعتمد على ترتيب المفاتيح: نطابق الأسماء بنمط، وما لا نطابقه لا يُستورد.
    /// </summary>
    public static IReadOnlyList<(string Invoice, string? Plate, decimal Litres, decimal Cost, decimal? Per100, DateTime At, string? OdoImage, decimal ServiceFee)> ParseJson(string? body)
    {
        var list = new List<(string, string?, decimal, decimal, decimal?, DateTime, string?, decimal)>();
        if (string.IsNullOrWhiteSpace(body)) return list;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            foreach (var el in Rows(doc.RootElement, 0))
            {
                if (el.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                string? Str(params string[] names)
                {
                    foreach (var p in el.EnumerateObject())
                    {
                        var k = p.Name.ToLowerInvariant();
                        if (names.Any(n => k == n || k.Contains(n)))
                            return p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString() : p.Value.ToString();
                    }
                    return null;
                }
                decimal? Num(params string[] names)
                {
                    var s = Str(names);
                    return decimal.TryParse((s ?? "").Replace(",", ""), System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : (decimal?)null;
                }
                var invoice = Str("invoice_number", "invoice_no", "bill_number", "bill_no", "number", "id");
                var litres = Num("litre", "liter", "quantity", "qty", "volume", "fuel_quantity");
                var cost = Num("total", "amount", "cost", "value", "price_total");
                if (invoice is null || litres is null || litres <= 0 || cost is null || cost <= 0) continue;
                // اللوحة من حقل «vehicle» بالتحديد: البحث بالاحتواء يلتقط «vehicle_id» أو «vehicle_plate_image».
                string? PlateVal()
                {
                    foreach (var exact in new[] { "vehicle", "plate_number", "plate", "car_number" })
                        foreach (var p in el.EnumerateObject())
                            if (p.Name.Equals(exact, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                                return p.Value.GetString();
                    return null;
                }
                // صورة العدّاد: رابط http فقط. أي نص مكان صورة («There is no image») يُرفض ولا يُخزَّن.
                string? ImgVal(params string[] exacts)
                {
                    foreach (var exact in exacts)
                        foreach (var p in el.EnumerateObject())
                            if (p.Name.Equals(exact, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                var v = (p.Value.GetString() ?? "").Trim();
                                return v.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? v : null;
                            }
                    return null;
                }
                var plate = PlateVal();
                if (plate is not null)
                {
                    var compact = Regex.Replace(plate, @"\s+", "");   // «G F H-7 3 6» => «GFH-736»
                    var m = Regex.Match(compact, @"([A-Z]{3})[-]?(\d{3})");
                    plate = m.Success ? m.Groups[1].Value + "-" + m.Groups[2].Value : compact;
                }
                var odoImage = ImgVal("odometer_image") ?? ImgVal("fuel_pump_image", "extra_fuel_pump_image");
                var serviceFee = Num("service_fee", "servicefee", "commission") ?? 0m;
                var per100 = Num("consumption", "per_100", "per100");
                var atRaw = Str("created_at", "date", "bill_date", "datetime");
                var at = DateTime.TryParse(atRaw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal, out var dt) ? dt : DateTime.UtcNow.Date;
                list.Add((invoice!, plate, litres.Value, cost.Value, per100, at, odoImage, serviceFee));
            }
        }
        catch { /* رد غير متوقع ⇒ لا صفوف، ولا استيراد */ }
        return list;
    }

    /// <summary>نفس استخراج الصفوف للاستخدام في التشخيص.</summary>
    public static IEnumerable<System.Text.Json.JsonElement> RowsPublic(System.Text.Json.JsonElement root) => Rows(root, 0);

    private static IEnumerable<System.Text.Json.JsonElement> Rows(System.Text.Json.JsonElement root, int depth)
    {
        if (depth > 4) yield break;
        if (root.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var e in root.EnumerateArray())
            {
                if (e.ValueKind == System.Text.Json.JsonValueKind.Object) yield return e;
                else foreach (var x in Rows(e, depth + 1)) yield return x;
            }
            yield break;
        }
        if (root.ValueKind == System.Text.Json.JsonValueKind.Object)
            foreach (var p in root.EnumerateObject())
                foreach (var x in Rows(p.Value, depth + 1)) yield return x;
    }

    /// <summary>
    /// استخراج صفوف التعبئات من صفحة الفواتير. يقرأ الجدول خليةً خلية: رقم الفاتورة (أرقام طويلة)،
    /// اللوحة (٣ حروف + ٣ أرقام)، اللترات والتكلفة أرقام. ما لا يطابق الشكل لا يُستورد.
    /// </summary>
    public static IReadOnlyList<(string Invoice, string? Plate, decimal Litres, decimal Cost, decimal? Per100, DateTime At, string? OdoImage, decimal ServiceFee)> ParseRows(string? html)
    {
        var list = new List<(string, string?, decimal, decimal, decimal?, DateTime, string?, decimal)>();
        if (string.IsNullOrWhiteSpace(html)) return list;
        var rows = Regex.Matches(html, "<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        foreach (Match row in rows)
        {
            var cells = Regex.Matches(row.Groups[1].Value, "<t[dh][^>]*>(.*?)</t[dh]>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                .Select(m => Regex.Replace(m.Groups[1].Value, "<[^>]+>", " ").Replace("&nbsp;", " ").Trim())
                .Where(s => s.Length > 0).ToList();
            if (cells.Count < 5) continue;
            var invoice = cells.FirstOrDefault(c => Regex.IsMatch(c, @"^\d{6,}$"));
            if (invoice is null) continue;
            var plate = cells.Select(c => Regex.Match(c, @"\b([A-Z]{3})[-\s]?(\d{3})\b"))
                .FirstOrDefault(m => m.Success) is var pm && pm is not null && pm.Success ? pm.Value : null;
            var numbers = cells.Where(c => Regex.IsMatch(c, @"^[\d,]+(\.\d+)?$"))
                .Select(c => decimal.TryParse(c.Replace(",", ""), System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : (decimal?)null)
                .Where(v => v is not null).Select(v => v!.Value).ToList();
            if (numbers.Count < 2) continue;
            // أكبر رقمين عادةً: اللترات ثم التكلفة (التكلفة ≥ اللترات في السولار).
            var litres = numbers.OrderByDescending(n => n).Skip(1).First();
            var cost = numbers.OrderByDescending(n => n).First();
            var per100 = numbers.Where(n => n > 0 && n < 100).Select(n => (decimal?)n).FirstOrDefault();
            var date = cells.Select(c => Regex.Match(c, @"(\d{1,2})/(\d{1,2})/(\d{4})"))
                .FirstOrDefault(m => m.Success) is var dm && dm is not null && dm.Success
                ? new DateTime(int.Parse(dm.Groups[3].Value), int.Parse(dm.Groups[2].Value), int.Parse(dm.Groups[1].Value), 0, 0, 0, DateTimeKind.Utc)
                : DateTime.UtcNow.Date;
            list.Add((invoice, plate, litres, cost, per100, date, null, 0m));   // قراءة HTML لا تحمل صورة
        }
        return list;
    }

    /// <summary>مسار بيانات لوحة التحكم (من كود البوابة: DASHBOARD_DATA = "dashboard_data").</summary>
    public string DashboardDataUrl() => $"{BaseUrl}/dashboard_api/dashboard_data";
    /// <summary>مسار فروع الشركة (من كود البوابة: companyBranches).</summary>
    public string BranchesUrl() => $"{BaseUrl}/dashboard_api/companyBranches";

    /// <summary>نتيجة قراءة الأرصدة: الرقمان كما وصلا، ومصدر الإجمالي، ونص الرد للسجل.</summary>
    public sealed record BalanceResult(bool Ok, bool NeedsSession, int Status, string? Error,
        decimal? MainBalance, decimal? TotalBalance, string? TotalSource, string? SubscriptionName,
        DateTime? SubscriptionExpiry, string? RawJson);

    private HttpRequestMessage Build(string url, string? token, string? fingerprint, string? cookies)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        if (!string.IsNullOrWhiteSpace(fingerprint)) req.Headers.TryAddWithoutValidation("finger-print", fingerprint);
        if (!string.IsNullOrWhiteSpace(cookies)) req.Headers.TryAddWithoutValidation("Cookie", cookies);
        req.Headers.TryAddWithoutValidation("lang", "en");
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124 Safari/537.36");
        return req;
    }

    private static decimal? Num(System.Text.Json.JsonElement el)
    {
        if (el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetDecimal(out var d)) return d;
        if (el.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            var t = (el.GetString() ?? "").Replace(",", "").Trim();
            if (decimal.TryParse(t, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v)) return v;
        }
        return null;
    }

    /// <summary>
    /// يقرأ رصيد الشركة الرئيسي وإجمالي أرصدة الفروع بنفس جلسة الاستيراد.
    /// قراءة فقط: لا يكتب شيئًا عند البوابة. لا يخمّن: ما لم يُقرأ يبقى NULL ويُسجَّل السبب.
    /// </summary>
    public async Task<BalanceResult> BalancesAsync(string? token, string? fingerprint, string? cookies, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new BalanceResult(false, true, 0, "لا جلسة محفوظة (رمز الدخول مفقود)", null, null, null, null, null, null);
        try
        {
            using var req1 = Build(DashboardDataUrl(), token, fingerprint, cookies);
            using var res1 = await _http.SendAsync(req1, HttpCompletionOption.ResponseContentRead, ct);
            var body1 = await res1.Content.ReadAsStringAsync(ct);
            if ((int)res1.StatusCode is 401 or 403)
                return new BalanceResult(false, true, (int)res1.StatusCode, "انتهت جلسة بتروآب", null, null, null, null, null, body1);
            if (!res1.IsSuccessStatusCode)
                return new BalanceResult(false, false, (int)res1.StatusCode, $"البوابة ردّت {(int)res1.StatusCode} على dashboard_data", null, null, null, null, null, body1);

            using var req2 = Build(BranchesUrl(), token, fingerprint, cookies);
            using var res2 = await _http.SendAsync(req2, HttpCompletionOption.ResponseContentRead, ct);
            var body2 = await res2.Content.ReadAsStringAsync(ct);

            decimal? main = null, total = null; string? totalSource = null, subName = null; DateTime? subExpiry = null;
            try
            {
                using var d1 = System.Text.Json.JsonDocument.Parse(body1);
                if (d1.RootElement.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    if (data.TryGetProperty("wallet_balance", out var wb)) main = Num(wb);
                    foreach (var nm in new[] { "company_overall_balance", "overall_balance", "total_balance" })
                        if (total is null && data.TryGetProperty(nm, out var tb)) { var v = Num(tb); if (v is not null) { total = v; totalSource = nm; } }
                    foreach (var nm in new[] { "subscription_name", "package_name" })
                        if (subName is null && data.TryGetProperty(nm, out var sn) && sn.ValueKind == System.Text.Json.JsonValueKind.String) subName = sn.GetString();
                    foreach (var nm in new[] { "subscription_expiry", "subscription_expire_at", "package_expiry" })
                        if (subExpiry is null && data.TryGetProperty(nm, out var se) && se.ValueKind == System.Text.Json.JsonValueKind.String
                            && DateTime.TryParse(se.GetString(), out var dv)) subExpiry = dv;
                }
            }
            catch (Exception ex) { return new BalanceResult(false, false, (int)res1.StatusCode, "تعذّر تحليل dashboard_data: " + ex.Message, null, null, null, null, null, body1); }

            // الإجمالي إن لم يأتِ جاهزًا: جمع أرصدة الفروع من companyBranches (حقل wallet_balance أو balance لكل فرع).
            if (total is null && res2.IsSuccessStatusCode)
            {
                try
                {
                    using var d2 = System.Text.Json.JsonDocument.Parse(body2);
                    if (d2.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        decimal sum = 0m; var n = 0; string? field = null;
                        foreach (var br in arr.EnumerateArray())
                        {
                            if (br.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                            foreach (var nm in new[] { "wallet_balance", "balance" })
                                if (br.TryGetProperty(nm, out var bv)) { var v = Num(bv); if (v is not null) { sum += v.Value; n++; field ??= nm; } break; }
                        }
                        if (n > 0) { total = sum; totalSource = $"جمع {n} فرعًا من companyBranches.{field}"; }
                    }
                }
                catch { /* يبقى الإجمالي NULL بلا تخمين */ }
            }

            var raw = "{\"dashboard_data\":" + body1 + ",\"companyBranches\":" + body2 + "}";
            if (raw.Length > 200000) raw = raw[..200000];
            return new BalanceResult(main is not null, false, (int)res1.StatusCode,
                main is null ? "ردّ dashboard_data بلا حقل wallet_balance" : null,
                main, total, totalSource, subName, subExpiry, raw);
        }
        catch (Exception ex)
        {
            return new BalanceResult(false, false, 0, "تعذّر الوصول إلى البوابة: " + ex.Message, null, null, null, null, null, null);
        }
    }
}
