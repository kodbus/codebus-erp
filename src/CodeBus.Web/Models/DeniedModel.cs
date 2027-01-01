namespace CodeBus.Web.Models;

/// <summary>صفحة رفض واضحة (أمر main ٢٦ ديسمبر): بدل جسم فارغ عند فتح صفحة لا يملكها الحساب.</summary>
public sealed class DeniedModel
{
    public string Title { get; init; } = "غير مصرح";
    public string Message { get; init; } = "";
    public int Code { get; init; } = 403;
}
