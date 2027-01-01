namespace CodeBus.Core.Services;

/// <summary>
/// ناقل تلميح فوري: تُعلن طبقة الخدمات ماذا تغيّر (رحلة/مقاعد) فتضبطه طبقة الويب لتبثّه للمتصفحات في نفس اللحظة.
/// </summary>
public static class LiveHint
{
    public static Action<string>? Publish;
    public static void Send(string hint)
    {
        try { Publish?.Invoke(hint); } catch { }
    }
}
