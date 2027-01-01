using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// حارس جلسة التدريب (أمر المالك ١ يناير): يُفحص الرابط في الخادم على كل طلب — انتهى أو أُبطل يخرج فورًا.
/// والمسارات المالية والإدارية والحذف ممنوعة على المدرب بردّ 403 من الخادم لا بإخفاء في الشاشة.
/// </summary>
public sealed class TrainerSessionMiddleware
{
    // تصحيح المالك ١:٠٠ م: المدرب يدخل كل شيء كالمدير، والاستثناء الوحيد شاشات المستخدمين والصلاحيات.
    private static readonly string[] Blocked = { "/users", "/trainer", "/account/changepassword", "/owner" };

    private readonly RequestDelegate _next;

    public TrainerSessionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext ctx, TrainerLinkService links)
    {
        if (ctx.User?.Identity?.IsAuthenticated == true)
        {
            var token = ctx.User.FindFirst(Controllers.TrainerController.TokenClaim)?.Value;
            if (!string.IsNullOrEmpty(token))
            {
                if (!await links.IsValidAsync(token, ctx.RequestAborted))
                {
                    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    ctx.Response.Redirect("/trainer-ended");
                    return;
                }

                var path = (ctx.Request.Path.Value ?? "").ToLowerInvariant();
                var blocked = Blocked.Any(b => path == b || path.StartsWith(b + "/", StringComparison.Ordinal));
                if (blocked)
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    await ctx.Response.WriteAsync(
                        "<!DOCTYPE html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\">" +
                        "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                        "<title>غير مسموح في جلسة التدريب</title></head>" +
                        "<body style=\"font-family:system-ui,Tahoma,sans-serif;background:#0f172a;color:#e2e8f0;" +
                        "display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0\">" +
                        "<div style=\"background:#1e293b;border-radius:16px;padding:26px 22px;max-width:440px;text-align:center\">" +
                        "<h1 style=\"font-size:20px;margin:0 0 10px\">غير مسموح في جلسة التدريب</h1>" +
                        "<p style=\"color:#cbd5e1;line-height:1.9;margin:0\">هذه الشاشة محجوبة عن جلسة التدريب." +
                        " اطلب من المالك ما تحتاجه.</p>" +
                        "<p style=\"margin-top:14px\"><a href=\"/\" style=\"color:#f59e0b;text-decoration:none;font-weight:700\">" +
                        "العودة للرئيسية</a></p></div></body></html>");
                    return;
                }
            }
        }

        await _next(ctx);
    }
}
