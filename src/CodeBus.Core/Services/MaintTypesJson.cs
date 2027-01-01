using System.Text.Json;

namespace CodeBus.Core.Services;

/// <summary>
/// قراءة أنواع الصيانة من نص الإعدادات (settings.mtypes).
/// عيب أُبلغ عنه المالك ٢٨ ديسمبر: `TryGetInt32` يرمي استثناءً على قيمة JSON فارغة (null)،
/// فكانت القراءة تفشل كلها وترجع للقائمة الافتراضية بلا مدة كيلومترات. هذا التحليل يحمي من ذلك.
/// </summary>
public static class MaintTypesJson
{
    public sealed record Row(string Name, int Days, int? Km);

    public static List<Row> Parse(string? raw)
    {
        var list = new List<Row>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var name = el.TryGetProperty("n", out var np) && np.ValueKind == JsonValueKind.String ? (np.GetString() ?? "") : "";
                var days = el.TryGetProperty("d", out var dp) && dp.ValueKind == JsonValueKind.Number && dp.TryGetInt32(out var dv) ? dv : 30;
                var km = el.TryGetProperty("k", out var kp) && kp.ValueKind == JsonValueKind.Number && kp.TryGetInt32(out var kv) && kv > 0 ? kv : (int?)null;
                if (!string.IsNullOrWhiteSpace(name)) list.Add(new Row(name, days <= 0 ? 30 : days, km));
            }
        }
        catch { list.Clear(); }
        return list;
    }
}
