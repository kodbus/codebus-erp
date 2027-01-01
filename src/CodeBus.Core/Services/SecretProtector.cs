namespace CodeBus.Core.Services;

/// <summary>
/// تشفير الأسرار المحفوظة في قاعدة البيانات (أمر المالك ٣:٢٤ ص): مفتاح Google Drive يُخزَّن مشفّرًا
/// لا نصًّا صريحًا. التنفيذ في طبقة الويب بمفاتيح Data Protection الخاصة بالموقع.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plainText);
    /// <summary>يفكّ التشفير إن كانت القيمة مشفّرة، ويعيدها كما هي إن كانت قديمة بلا تشفير.</summary>
    string Unprotect(string stored);
}

/// <summary>بديل بلا تشفير — يُستخدم في الاختبارات أو إن لم يُسجَّل مشفّر.</summary>
public sealed class PassthroughSecretProtector : ISecretProtector
{
    public string Protect(string plainText) => plainText;
    public string Unprotect(string stored) => stored;
}
