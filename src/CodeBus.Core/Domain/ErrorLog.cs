namespace CodeBus.Core.Domain;

/// <summary>
/// سطر خطأ واحد: يُكتب من الوسيط عند أي استثناء غير معالج أو استجابة 500 (طلب المالك ٢٧ ديسمبر —
/// بطاقة «حال النظام» تعرض عدد أخطاء اليوم). لا يحمل أي بيانات شخصية غير مسار الصفحة والمستخدم.
/// </summary>
public class ErrorLog
{
    public int Id { get; set; }
    public DateTime AtUtc { get; set; }
    public string? UserName { get; set; }
    public string Path { get; set; } = string.Empty;
    public string Method { get; set; } = "GET";
    public int StatusCode { get; set; } = 500;
    public string? Message { get; set; }
}
