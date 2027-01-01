using CodeBus.Core.Domain;

namespace CodeBus.Core.Data;

/// <summary>
/// كاش قصير العمر للبيانات الثابتة (أمر المالك ٢٥ ديسمبر: تسريع التنقل):
/// المكاتب والإعدادات. عمره ثوانٍ معدودة، ويُبطَل فورًا عند أي كتابة من داخل البرنامج،
/// فلا تُعرض بيانات قديمة بعد تعديل.
/// </summary>
public static class StaticCache
{
    private static readonly object Gate = new();
    // مفتاح النطاق = قاعدة البيانات نفسها، حتى لا تختلط بيانات اختبار بآخر أو قاعدة بقاعدة.
    private static readonly Dictionary<string, (IReadOnlyList<Office> All, IReadOnlyList<Office> Active, DateTime At)> Offices = new();
    private static readonly Dictionary<string, (Dictionary<string, string> Value, DateTime At)> Settings = new();

    /// <summary>نطاق التخزين: اسم ملف/قاعدة البيانات من نص الاتصال.</summary>
    public static string Scope(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return "default";
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = part.Trim();
            if (t.StartsWith("Data Source", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("Database", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("Initial Catalog", StringComparison.OrdinalIgnoreCase))
                return t.Split('=', 2).Last().Trim();
        }
        return connectionString;
    }

    private static readonly TimeSpan OfficesTtl = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SettingsTtl = TimeSpan.FromSeconds(10);

    public static bool TryOffices(string scope, bool onlyActive, out IReadOnlyList<Office> value)
    {
        lock (Gate)
        {
            if (Offices.TryGetValue(scope, out var e) && DateTime.UtcNow - e.At < OfficesTtl)
            {
                value = onlyActive ? e.Active : e.All;
                return true;
            }
        }
        value = Array.Empty<Office>();
        return false;
    }

    public static void PutOffices(string scope, IReadOnlyList<Office> all)
    {
        lock (Gate) { Offices[scope] = (all, all.Where(o => o.IsActive).ToList(), DateTime.UtcNow); }
    }

    public static void InvalidateOffices(string scope)
    {
        lock (Gate) { Offices.Remove(scope); }
    }

    public static bool TrySettings(string scope, out Dictionary<string, string> value)
    {
        lock (Gate)
        {
            if (Settings.TryGetValue(scope, out var e) && DateTime.UtcNow - e.At < SettingsTtl) { value = e.Value; return true; }
        }
        value = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return false;
    }

    public static void PutSettings(string scope, Dictionary<string, string> all)
    {
        lock (Gate) { Settings[scope] = (all, DateTime.UtcNow); }
    }

    public static void InvalidateSettings(string scope)
    {
        lock (Gate) { Settings.Remove(scope); }
    }
}
