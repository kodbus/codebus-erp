using CodeBus.Core.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CodeBus.Web.Infrastructure;

/// <summary>حارس صلاحيات على مستوى الإجراء: الدور الذي لا يملك الصلاحية لا يصل أصلًا.</summary>
public sealed class CapabilityFilter : IAuthorizationFilter
{
    private readonly Capability _capability;

    public CapabilityFilter(Capability capability) => _capability = capability;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        // [AllowAnonymous] يتقدّم على هذا الحارس: نقاط الدفع الآلية (بمفتاح X-Api-Key) لا تملك مستخدمًا مسجّلًا،
        // وكانت ترجع 302 إلى صفحة الدخول بدل 401/200. الحارس هنا للشاشات فقط.
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
            return;

        var user = context.HttpContext.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            context.Result = new ChallengeResult();
            return;
        }

        var role = user.ToRole();
        // التجاوزات الفردية تُحترم هنا: السحب يمنع حتى لو كان الدور يملكها، والمنح يفتح حتى لو لم يملكها.
        if (role is null || !CodeBus.Core.Services.PermissionService.Can(role.Value, user.ToPermOverrides(), _capability))
        {
            // توحيد شاشات الرفض (أمر main ٢٦ ديسمبر): صفحة «غير مصرح» العربية بدل صفحة الهبوط أو 404 بلا كلمة.
            context.Result = new RedirectToActionResult("Denied", "Home", new
            {
                code = 403,
                title = "غير مصرح لك بفتح هذه الشاشة",
                message = "هذه الشاشة تحتاج صلاحية لا يملكها حسابك. تواصل مع المالك إذا كنت تحتاجها."
            });
        }
    }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequireCapabilityAttribute : TypeFilterAttribute
{
    public RequireCapabilityAttribute(Capability capability) : base(typeof(CapabilityFilter))
    {
        Arguments = new object[] { capability };
    }
}
