namespace CodeBus.Web;

/// <summary>
/// بصمة البناء المنشور: تُقرأ من ملف build.txt بجوار التطبيق (يكتبه سكربت النشر)،
/// وتُعرض في تذييل كل صفحة حتى يُثبت ما يعمل فعلًا على السيرفر لا ما على القرص فقط.
/// </summary>
public static class BuildInfo
{
    public static string BuildId { get; } = Load().id;
    public static string DeployedCairo { get; } = Load().cairo;
    public static string Label => DeployedCairo == "—" || DeployedCairo.Length == 0 ? $"البناء {BuildId}" : $"البناء {BuildId}";

    private static (string id, string cairo) _cache;
    private static bool _loaded;

    private static (string id, string cairo) Load()
    {
        if (_loaded) return _cache;
        _loaded = true;
        _cache = ("—", "—");
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "build.txt");
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                var id = lines.Length > 0 ? lines[0].Trim() : "—";
                var cairo = lines.Length > 1 ? lines[1].Trim() : "—";
                _cache = (id, cairo);
            }
            else
            {
                var asm = typeof(BuildInfo).Assembly;
                var ver = asm.GetName().Version?.ToString() ?? "—";
                var t = File.GetLastWriteTimeUtc(asm.Location);
                var cairo = t.AddHours(2).ToString("dd/MM/yyyy HH:mm:ss");
                _cache = (ver, cairo + " (وقت الملف)");
            }
        }
        catch { }
        return _cache;
    }
}
