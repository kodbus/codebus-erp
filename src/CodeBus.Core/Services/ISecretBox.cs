namespace CodeBus.Core.Services;

/// <summary>
/// تشفير سرّ على الخادم (كلمة مرور eTrack). لا يُكتب السرّ في الكود ولا في المستودع،
/// ولا تُعيده أي شاشة — الشاشة تعرف «محفوظة» أو «غير محفوظة» فقط.
/// </summary>
public interface ISecretBox
{
    string Protect(string plain);
    /// <summary>يفكّ التشفير؛ يعيد null إن كانت القيمة غير صالحة أو غير مشفّرة.</summary>
    string? Unprotect(string cipher);
}
