using CodeBus.Core.Data;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// الحارس الواحد لنطاق المكاتب: يقرأ مكاتب المستخدم من حسابه ويضعها على DbContext للطلب.
/// لا نطاق محدد ⇒ لا شيء يتغيّر. وهذا يغطي الرحلات والتذاكر والخزينة والشحنات والمخزون وكل تقرير يقرأها.
/// </summary>
public sealed class OfficeScopeMiddleware
{
    private readonly RequestDelegate _next;

    public OfficeScopeMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, CodeBusDbContext db)
    {
        // أمر المالك ٢٥ ديسمبر: مجموعة المستخدمين بنطاق مكاتب — عضو مجموعة نشطة يعمل على مكاتبها.
        // الأدوار التي ترى كل المكاتب (مالك/مدير/محاسب) لا تتقيّد، وسلوك من بلا مجموعة كما هو.
        if (context.User?.Identity?.IsAuthenticated == true)
        {
            var userId = context.User.ToUserId() ?? 0;
            var role = context.User.ToRole();
            if (userId > 0 && role is not (CodeBus.Core.Domain.Role.Owner or CodeBus.Core.Domain.Role.Manager or CodeBus.Core.Domain.Role.Accountant))
            {
                var groupScope = await CodeBus.Core.Services.UserGroupService.ScopeForUserAsync(db, userId, context.RequestAborted);
                if (groupScope.Length > 0)
                {
                    db.ScopeOfficeIds = groupScope;
                    await _next(context);
                    return;
                }
            }
        }

        var raw = context.User?.Identity?.IsAuthenticated == true ? context.User.ToOfficeScope() : "";
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var ids = raw.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.TryParse(x.Trim(), out var n) ? n : 0)
                .Where(n => n > 0).Distinct().ToArray();
            if (ids.Length > 0) db.ScopeOfficeIds = ids;
        }
        await _next(context);
    }
}
