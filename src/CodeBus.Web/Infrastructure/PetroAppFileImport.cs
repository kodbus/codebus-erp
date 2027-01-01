using System.Text.Json;
using CodeBus.Core.Services;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// استيراد ملف تعبئات بتروآب (أمر main ٢٨ ديسمبر): البيانات وحدها تنتقل، لا اعتماد ولا رمز.
/// الصيغة: {"bills":[{billNumber, branch, plate, tripNumber, fuelType, fuelPrice, liters, cost, driverName, date}]}
/// لا نرفض صفًّا للوحة مجهولة: يُسجَّل موسومًا «لوحة غير مربوطة» حتى يربطها المالك.
/// الصفوف المرفوضة تُعدّ بسببها (ناقص رقم فاتورة · لترات أو تكلفة غير موجبة · تاريخ غير مقروء) ولا تُستورد.
/// </summary>
public static class PetroAppFileImport
{
    public sealed record Parsed(
        IReadOnlyList<PetroAppImportService.FillDto> Fills,
        IReadOnlyList<string> Rejected);

    public static Parsed Parse(string? json, DateTime fallbackUtc)
    {
        var fills = new List<PetroAppImportService.FillDto>();
        var rejected = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) return new Parsed(fills, new[] { "الملف فارغ." });

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (Exception ex) { return new Parsed(fills, new[] { "الملف ليس JSON صحيحًا: " + ex.Message }); }

        using (doc)
        {
            JsonElement arr;
            if (doc.RootElement.ValueKind == JsonValueKind.Array) arr = doc.RootElement;
            else if (doc.RootElement.ValueKind == JsonValueKind.Object
                     && (doc.RootElement.TryGetProperty("bills", out arr) || doc.RootElement.TryGetProperty("fills", out arr)))
            { /* جاهز */ }
            else return new Parsed(fills, new[] { "لم أجد قائمة «bills» في الملف." });

            var index = 0;
            foreach (var e in arr.EnumerateArray())
            {
                index++;
                if (e.ValueKind != JsonValueKind.Object) { rejected.Add($"صف {index}: ليس كائنًا."); continue; }

                string? S(params string[] names)
                {
                    foreach (var n in names)
                        if (e.TryGetProperty(n, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                            return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
                    return null;
                }
                decimal? D(params string[] names)
                {
                    var s = S(names);
                    return decimal.TryParse((s ?? "").Replace(",", ""), System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : (decimal?)null;
                }

                var bill = S("billNumber", "invoiceNumber", "invoice_number");
                if (string.IsNullOrWhiteSpace(bill)) { rejected.Add($"صف {index}: بلا رقم فاتورة."); continue; }

                var litres = D("liters", "litres", "quantity");
                var cost = D("cost", "total", "amount");
                if (litres is null or <= 0) { rejected.Add($"فاتورة {bill}: لترات غير صحيحة — لم تُستورد."); continue; }
                if (cost is null or <= 0) { rejected.Add($"فاتورة {bill}: تكلفة غير صحيحة — لم تُستورد."); continue; }

                var dateRaw = S("date", "at", "created_at");
                var at = fallbackUtc;
                if (!string.IsNullOrWhiteSpace(dateRaw))
                {
                    // بتروآب ترسل وقت التعبئة بتوقيت القاهرة **بلا منطقة زمنية**. كان يُقرأ على أنه UTC
                    // فتظهر كل تعبئة متأخرة ساعتين، وتعبئات ١٠ م–١٢ م تنتقل إلى اليوم التالي (عيب ٢٩ ديسمبر).
                    var raw = dateRaw!.Trim();
                    var hasZone = System.Text.RegularExpressions.Regex.IsMatch(raw, @"(?i)(Z|[+-]\d{2}:?\d{2})$");
                    if (hasZone)
                    {
                        if (DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AdjustToUniversal, out var dt)) at = dt;
                        else { rejected.Add($"فاتورة {bill}: تاريخ غير مقروء ({dateRaw}) — لم تُستورد."); continue; }
                    }
                    else if (DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                             System.Globalization.DateTimeStyles.None, out var local))
                        at = CodeBus.Core.Services.Fmt.FromCairo(local);
                    else if (DateTime.TryParseExact(raw, new[] { "yyyy/MM/dd", "dd/MM/yyyy", "yyyy-MM-dd" },
                             System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d2))
                        at = CodeBus.Core.Services.Fmt.FromCairo(d2);
                    else { rejected.Add($"فاتورة {bill}: تاريخ غير مقروء ({dateRaw}) — لم تُستورد."); continue; }
                }

                fills.Add(new PetroAppImportService.FillDto(
                    bill!.Trim(),
                    S("branch"),
                    S("plate", "plateNumber"),
                    null,
                    S("tripNumber"),
                    S("fuelType") ?? "سولار",
                    D("fuelPrice", "pricePerLitre") ?? 0m,
                    litres.Value,
                    cost.Value,
                    null,
                    D("consumptionPer100"),
                    D("serviceFee", "commission") ?? 0m,
                    S("driverName"),
                    null,
                    at,
                    D("odometer", "odometerKm", "counter", "km")));
            }
        }
        return new Parsed(fills, rejected);
    }
}
