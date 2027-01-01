using System.Text.RegularExpressions;

namespace CodeBus.Core.Services;

/// <summary>
/// أمر المالك ٢٨ ديسمبر: شاشة مستقلة لحسابات الموظفين.
/// قاعدة الحماية: «الحذف لا يمسّ الحساب القديم لكل مكتب» — الحساب القديم هو ما لا يتبع نمط «رمز المكتب-رقم»،
/// فلا يُعطَّل من هذه الشاشة ولا يُحذف، ويبقى كما هو.
/// </summary>
public static class StaffAccounts
{
    /// <summary>هل اسم الدخول من حسابات التزويد (رمز المكتب + شرطة + رقم)؟</summary>
    public static bool IsProvisioned(string? userName, string? officeCode)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(officeCode)) return false;
        return Regex.IsMatch(userName.Trim(), "^" + Regex.Escape(officeCode.Trim()) + @"-\d+$",
            RegexOptions.IgnoreCase);
    }

    /// <summary>الحساب القديم للمكتب: لا يتبع نمط التزويد ⇒ محمي من الحذف.</summary>
    public static bool IsLegacy(string? userName, string? officeCode) => !IsProvisioned(userName, officeCode);

    /// <summary>ترتيب الشاشة: أبجديًّا باسم الدخول، ثم الاسم.</summary>
    public static IReadOnlyList<T> Sort<T>(IEnumerable<T> rows, Func<T, string?> userName, Func<T, string?> fullName)
        => rows.OrderBy(r => userName(r) ?? "", StringComparer.OrdinalIgnoreCase)
               .ThenBy(r => fullName(r) ?? "", StringComparer.OrdinalIgnoreCase)
               .ToList();
}
