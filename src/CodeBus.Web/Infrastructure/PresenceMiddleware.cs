using System.Collections.Concurrent;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// يسجّل «من هو داخل البرنامج الآن» من كل طلب حقيقي لمستخدم مسجَّل.
/// يكتب في قاعدة البيانات مرة كل دقيقة لكل مستخدم على الأكثر، فلا يُثقل الخادم.
/// </summary>
public sealed class PresenceMiddleware
{
    private static readonly ConcurrentDictionary<int, DateTime> LastWrite = new();
    private readonly RequestDelegate _next;

    public PresenceMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext ctx, PresenceService presence)
    {
        await _next(ctx);

        try
        {
            if (ctx.User?.Identity?.IsAuthenticated != true) return;
            var userId = ctx.User.ToUserId() ?? 0;
            if (userId <= 0) return;
            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/css") || path.StartsWith("/js") || path.StartsWith("/img")
                || path.StartsWith("/media") || path.StartsWith("/lib") || path.StartsWith("/hubs")) return;

            var now = DateTime.UtcNow;
            if (LastWrite.TryGetValue(userId, out var last) && (now - last).TotalSeconds < 60) return;
            LastWrite[userId] = now;

            var idle = await presence.IdleMinutesAsync(ctx.RequestAborted);
            var device = Machine.Describe(ctx);
            var ip = ctx.Connection.RemoteIpAddress?.ToString();
            await presence.TouchAsync(userId, device, ip, idle, ctx.RequestAborted);
        }
        catch
        {
            // تسجيل الحضور لا يُسقط أي طلب.
        }
    }
}
