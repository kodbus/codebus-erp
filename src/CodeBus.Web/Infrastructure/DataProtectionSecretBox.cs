using CodeBus.Core.Services;
using Microsoft.AspNetCore.DataProtection;

namespace CodeBus.Web.Infrastructure;

/// <summary>تشفير أسرار الخادم بمفاتيح DataProtection المحفوظة في مجلد المفاتيح.</summary>
public class DataProtectionSecretBox : ISecretBox
{
    private readonly IDataProtector _protector;

    public DataProtectionSecretBox(IDataProtectionProvider provider)
        => _protector = provider.CreateProtector("codebus.secrets.v1");

    public string Protect(string plain) => _protector.Protect(plain);

    public string? Unprotect(string cipher)
    {
        try { return _protector.Unprotect(cipher); }
        catch { return null; }
    }
}
