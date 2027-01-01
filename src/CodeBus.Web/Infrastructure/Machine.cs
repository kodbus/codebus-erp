namespace CodeBus.Web.Infrastructure;

public static class Machine
{
    /// <summary>وصف مختصر للجهاز يُكتب في سجل التدقيق: عنوان الشبكة ونوع المتصفح.</summary>
    public static string Describe(HttpContext? http)
    {
        if (http is null) return "غير معروف";
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "غير معروف";
        var ua = http.Request.Headers.UserAgent.ToString();
        if (ua.Length > 160) ua = ua[..160];
        return $"{ip} | {ua}".Trim();
    }
}
