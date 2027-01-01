using System.Security.Claims;
using CodeBus.Core.Domain;

namespace CodeBus.Web.Infrastructure;

public static class ClaimsExtensions
{
    public const string RoleClaim = "codebus_role";
    public const string FullNameClaim = "codebus_fullname";
    public const string UserIdClaim = "codebus_userid";
    public const string OfficeIdClaim = "codebus_officeid";

    public static Role? ToRole(this ClaimsPrincipal? principal)
    {
        var raw = principal?.FindFirst(RoleClaim)?.Value;
        return int.TryParse(raw, out var value) && Enum.IsDefined(typeof(Role), value) ? (Role)value : null;
    }

    public static int? ToUserId(this ClaimsPrincipal? principal)
        => int.TryParse(principal?.FindFirst(UserIdClaim)?.Value, out var id) ? id : null;

    public static string ToFullName(this ClaimsPrincipal? principal)
        => principal?.FindFirst(FullNameClaim)?.Value ?? principal?.Identity?.Name ?? "";

    /// <summary>تجاوزات الصلاحيات الفردية للمستخدم الحالي (فارغة = لا تجاوز).</summary>
    public static string ToPermOverrides(this ClaimsPrincipal? principal)
        => principal?.FindFirst("perm")?.Value ?? "";

    /// <summary>نطاق المكاتب المسموحة (فارغ = سلوك الدور).</summary>
    public static string ToOfficeScope(this ClaimsPrincipal? principal)
        => principal?.FindFirst("scope")?.Value ?? "";

    public static int? ToOfficeId(this ClaimsPrincipal? principal)
        => int.TryParse(principal?.FindFirst(OfficeIdClaim)?.Value, out var id) ? id : null;

    public static Actor ToActor(this ClaimsPrincipal? principal, string? machine = null)
    {
        var role = principal.ToRole() ?? Role.BookingClerk;
        return new Actor(principal.ToUserId() ?? 0, principal?.Identity?.Name ?? "", role, machine, principal.ToOfficeId());
    }

    public static ClaimsPrincipal ToPrincipal(this AppUser user, string authenticationType = "CodeBus")
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName),
            new(UserIdClaim, user.Id.ToString()),
            new(FullNameClaim, user.FullName),
            new(RoleClaim, ((int)user.Role).ToString()),
            new(OfficeIdClaim, user.OfficeId?.ToString() ?? ""),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("perm", user.PermOverrides ?? ""),
            new("scope", user.OfficeScope ?? ""),
            new("must_change", user.MustChangePassword ? "1" : "0")
        };
        var identity = new ClaimsIdentity(claims, authenticationType);
        return new ClaimsPrincipal(identity);
    }
}
