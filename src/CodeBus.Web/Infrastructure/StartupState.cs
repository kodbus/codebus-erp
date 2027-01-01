namespace CodeBus.Web.Infrastructure;

/// <summary>
/// حالة تهيئة التطبيق عند الإقلاع. الفشل لا يُسقط العملية (كما حدث في ٢٥ ديسمبر: ٥٠٠٫٣٠ بلا نص)،
/// بل يُعرض للمستخدم ردّ عربي ٥٠٣ يذكر السبب، ويُسجَّل كاملًا في سجل الخادم.
/// </summary>
public sealed class StartupState
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
}
