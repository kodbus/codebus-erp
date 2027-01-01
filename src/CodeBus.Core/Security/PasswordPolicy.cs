namespace CodeBus.Core.Security;

/// <summary>
/// سياسة قوة كلمة المرور (بند الحماية ٥ في ورقة المالك). دالة نقية: نص يدخل، ونتيجة تخرج، بلا قاعدة.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;

    /// <summary>كلمات شائعة تُرفض ولو طالت — لا تُخزَّن هنا أي كلمة مرور مستخدمة فعلًا.</summary>
    private static readonly string[] Banned =
    {
        "password", "passw0rd", "12345678", "123456789", "1234567890", "qwertyuiop", "qwerty123",
        "admin123", "welcome1", "iloveyou", "codebus", "letmein1", "abc123456", "1qaz2wsx3edc"
    };

    public sealed record Result(bool Ok, string? Error);

    public static Result Validate(string? password)
    {
        var p = password ?? string.Empty;
        if (p.Length < MinLength)
            return new Result(false, $"كلمة المرور يجب ألا تقل عن {MinLength} أحرف.");
        if (p.Any(char.IsWhiteSpace))
            return new Result(false, "كلمة المرور لا تحتوي مسافات.");
        if (!p.Any(char.IsLetter))
            return new Result(false, "كلمة المرور يجب أن تحتوي حرفًا واحدًا على الأقل.");
        if (!p.Any(char.IsDigit))
            return new Result(false, "كلمة المرور يجب أن تحتوي رقمًا واحدًا على الأقل.");
        var low = p.ToLowerInvariant();
        if (Banned.Any(b => low.Contains(b)))
            return new Result(false, "كلمة المرور تحتوي كلمة شائعة يسهل تخمينها. اختر غيرها.");
        if (p.Distinct().Count() < 4)
            return new Result(false, "كلمة المرور مكرّرة الحروف. اختر كلمة أقوى.");
        return new Result(true, null);
    }
}
