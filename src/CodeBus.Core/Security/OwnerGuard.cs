namespace CodeBus.Core.Security;

/// <summary>
/// حماية حساب المالك: بريدا المالك ثابتان في النظام، لا يُعطَّلان ولا يُعدَّل دورهما
/// ولا يضع لهما أحد كلمة مرور غير المالك نفسه. القاعدة من المالك: حسابه دائم ولا يتغيّر.
/// </summary>
public static class OwnerGuard
{
    public static readonly string[] OwnerEmails =
    {
        "owner@example.com"
    };

    /// <summary>هل هذا الحساب من حسابات المالك المحمية؟</summary>
    public static bool IsProtected(Domain.AppUser? user)
    {
        if (user is null) return false;
        var email = (user.Email ?? string.Empty).Trim().ToLowerInvariant();
        var name = (user.UserName ?? string.Empty).Trim().ToLowerInvariant();
        foreach (var owner in OwnerEmails)
        {
            if (email == owner || name == owner) return true;
        }
        return false;
    }

    public static bool IsOwnerEmail(string? email)
        => !string.IsNullOrWhiteSpace(email) && OwnerEmails.Contains(email.Trim().ToLowerInvariant());
}
