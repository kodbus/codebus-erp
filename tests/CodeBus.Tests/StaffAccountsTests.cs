using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل شاشة حسابات الموظفين (أمر المالك ٢٨ ديسمبر): «الحذف لا يمسّ الحساب القديم لكل مكتب».
/// الحساب القديم = ما لا يتبع نمط «رمز المكتب-رقم» ⇒ محمي من التعطيل.
/// والترتيب أبجديًّا باسم الدخول.
/// </summary>
public class StaffAccountsTests
{
    [Fact(DisplayName = "حساب التزويد «OF1-3» يُعطَّل، والحساب القديم «legacyuser» محمي")]
    public void Provisioned_Is_Deletable_Legacy_Is_Protected()
    {
        Assert.True(StaffAccounts.IsProvisioned("OF1-3", "OF1"));
        Assert.False(StaffAccounts.IsLegacy("OF1-3", "OF1"));
        Assert.True(StaffAccounts.IsLegacy("legacyuser", "OF1"));
        Assert.False(StaffAccounts.IsProvisioned("legacyuser", "OF1"));
    }

    [Fact(DisplayName = "حساب مكتب آخر لا يُحسب تزويدًا لمكتبنا")]
    public void Other_Office_Prefix_Is_Not_Provisioned_Here()
    {
        Assert.False(StaffAccounts.IsProvisioned("OF2-3", "OF1"));
        Assert.True(StaffAccounts.IsProvisioned("of2-7", "OF2"));
    }

    [Fact(DisplayName = "الشاشة مرتّبة أبجديًّا باسم الدخول")]
    public void Sort_Is_Alphabetical()
    {
        var rows = new[] { ("OF1-3", "ج"), ("OF1-1", "أ"), ("OF2-2", "ب") };
        var sorted = StaffAccounts.Sort(rows, r => r.Item1, r => r.Item2);
        Assert.Equal(new[] { "OF1-1", "OF1-3", "OF2-2" }, sorted.Select(r => r.Item1).ToArray());
    }
}
