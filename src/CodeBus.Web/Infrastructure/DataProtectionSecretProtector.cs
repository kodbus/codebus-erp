using CodeBus.Core.Services;
using Microsoft.AspNetCore.DataProtection;

namespace CodeBus.Web.Infrastructure;

/// <summary>تشفير أسرار قاعدة البيانات بمفاتيح Data Protection الخاصة بالموقع (App_Data/keys).</summary>
public sealed class DataProtectionSecretProtector : ISecretProtector
{
    private readonly IDataProtector _p;
    public DataProtectionSecretProtector(IDataProtectionProvider provider)
        => _p = provider.CreateProtector("CodeBus.Secrets.v1");

    public string Protect(string plainText) => _p.Protect(plainText);

    public string Unprotect(string stored)
    {
        try { return _p.Unprotect(stored); }
        catch { return stored; }
    }
}
