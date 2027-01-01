namespace CodeBus.Core.Services;

/// <summary>
/// إضاءة زر القائمة الجانبية (عيب حيّ ٢٨ ديسمبر: «الأسطول» و«الصيانة» كانا يُضيئان معًا).
/// السبب: الشرطان كانا يتقاطعان — شرط الأسطول كان «Fleet إلا MaintenanceReport»، وشرط الصيانة قائمة إجراءات.
/// القاعدة الآن: إجراءات الصيانة تُضاء فيها «الصيانة» وحدها، وما عداها في Fleet يُضيء «الأسطول» وحده.
/// </summary>
public static class NavActive
{
    /// <summary>إجراءات Fleet التي تنتمي إلى شاشة الصيانة.</summary>
    public static readonly string[] MaintenanceActions =
    {
        "Maintenance", "Preventive", "Tires", "Warranty", "MaintenanceReport", "Report", "Economics"
    };

    public static bool IsMaintenance(string? controller, string? action)
        => string.Equals(controller, "Fleet", StringComparison.OrdinalIgnoreCase)
           && action is not null && MaintenanceActions.Contains(action, StringComparer.OrdinalIgnoreCase);

    public static bool IsFleet(string? controller, string? action)
        => string.Equals(controller, "Fleet", StringComparison.OrdinalIgnoreCase) && !IsMaintenance(controller, action);
}
