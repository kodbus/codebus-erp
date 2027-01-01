using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// أمر المالك ١ يناير (بعد فشل رابط /dl مرتين): تنزيل الحزم من مسار ثابت يخدمه البرنامج نفسه
/// بترويسة «تنزيل ملف» — لا يعتمد على مجلد ساكن قد يُعاد نشره، ويعمل من متصفح داخل التطبيقات.
/// الملفات تُحفظ في App_Data/dl خارج wwwroot.
/// </summary>
[AllowAnonymous]
public class DownloadController : Controller
{
    private readonly IWebHostEnvironment _env;

    public DownloadController(IWebHostEnvironment env) => _env = env;

    private string Dir => Path.Combine(_env.ContentRootPath ?? AppContext.BaseDirectory, "App_Data", "dl");

    private IActionResult Send(string fileName, string downloadName, string mime)
    {
        var full = Path.Combine(Dir, fileName);
        if (!System.IO.File.Exists(full))
            return Content("الملف غير موجود على الخادم الآن. أبلغ الإدارة.", "text/plain; charset=utf-8");
        Response.Headers["Content-Disposition"] = $"attachment; filename=\"{downloadName}\"";
        return PhysicalFile(full, mime, enableRangeProcessing: true);
    }

    [HttpGet("/Download/Desktop")]
    public IActionResult Desktop() => Send("CodeBus-Desktop.zip", "CodeBus-Desktop.zip", "application/zip");

    [HttpGet("/Download/Android")]
    public IActionResult Android() => Send("CodeBus.apk", "CodeBus.apk", "application/vnd.android.package-archive");

    /// <summary>صفحة تنزيل بسيطة بمسار ثابت — لا تعتمد على ملف ساكن.</summary>
    [HttpGet("/Download")]
    public IActionResult Index() => Content(@"<!DOCTYPE html>
<html lang=""ar"" dir=""rtl""><head><meta charset=""utf-8""/><meta name=""viewport"" content=""width=device-width,initial-scale=1""/>
<title>تنزيل كود باص</title>
<style>body{font-family:Tahoma,Arial,sans-serif;background:#eef2f7;color:#16233a;margin:0;padding:20px 14px}
.card{background:#fff;border-radius:18px;padding:18px;max-width:560px;margin:0 auto 12px;box-shadow:0 10px 28px rgba(11,31,58,.1)}
a.btn{display:block;text-align:center;background:#f5a623;color:#1f1300;font-weight:800;text-decoration:none;border-radius:14px;padding:14px;margin:10px 0}
a.b2{background:#0f2a4a;color:#fff}ol{line-height:2;font-size:15px}.n{background:#f0fdf4;border:1px solid #bbf7d0;border-radius:12px;padding:10px;font-size:14px;color:#14532d}
.w{background:#fffbeb;border:1px solid #fde68a;border-radius:12px;padding:10px;font-size:13.5px;color:#78350f;margin-top:8px}</style></head><body>
<div class=""card""><h2>كود باص — نسخة ويندوز</h2>
<a class=""btn"" href=""/Download/Desktop"">تنزيل نسخة ويندوز (ZIP)</a>
<div class=""n""><b>لا يحتاج تثبيت أي شيء</b> — فك الضغط وافتح CodeBus.exe.</div>
<ol><li>اضغط الرابط وانتظر انتهاء التنزيل (الحجم ~٦٤ ميجا).</li><li>كليك يمين على الملف ← Extract All.</li><li>افتح CodeBus.exe من المجلد.</li></ol>
<div class=""w"">افتح الرابط من متصفح عادي (Chrome أو Safari)، لا من داخل واتساب أو تليجرام — متصفحات التطبيقات تمنع تنزيل الملفات الكبيرة.</div>
<div class=""w"">لا تنقل CodeBus.exe وحده خارج مجلده ولا تشغّله من داخل ملف المضغوط.</div></div>
<div class=""card""><h2>كود باص — نسخة الأندرويد</h2>
<a class=""btn b2"" href=""/Download/Android"">تنزيل APK</a></div>
</body></html>", "text/html; charset=utf-8");
}
