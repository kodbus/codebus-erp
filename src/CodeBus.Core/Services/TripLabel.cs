using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// نص خيار الرحلة في كل قوائم الاختيار (طلب المالك ٢٨ ديسمبر): رقم الحافلة يظهر دائمًا في آخر السطر،
/// والرحلة بلا حافلة تُكتب «بلا حافلة» صراحةً — لا فراغ يفهمه المستخدم على أنه خطأ.
/// مصدر واحد لكل الشاشات، فلا تختلف القوائم.
/// </summary>
public static class TripLabel
{
    public static string BusSuffix(Trip t)
        => string.IsNullOrWhiteSpace(t.BusNumber) ? " · بلا حافلة" : $" · حافلة {t.BusNumber.Trim()}";

    /// <summary>الوصف الكامل: الخط · التاريخ · الوقت · حافلة N (أو بلا حافلة).</summary>
    public static string Option(Trip t)
        => $"{t.LineName} · {Fmt.Date(t.DepartureAtUtc)} · {Fmt.Time12(t.DepartureAtUtc)}{BusSuffix(t)}";
}
