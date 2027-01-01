using CodeBus.Core.Domain;
using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// قاعدة المالك ٣١ ديسمبر: «يتم التعامل على الرحلة حتى الساعة ٥ صباحًا أو يتم غلقها».
/// آخر لحظة للبيع على رحلة = الساعة ٥:٠٠ صباحًا (قابلة للتعديل من الإعدادات) من اليوم التالي لتاريخ انطلاقها بتوقيت القاهرة.
/// بعدها: لا إصدار تذكرة، والرحلة تُغلق تلقائيًا (إغلاق لا حذف).
/// </summary>
public static class SaleWindow
{
    public const int DefaultCutoffHour = 5;

    /// <summary>ساعة الإقفال من الإعدادات (٠–١٢)، والافتراضي ٥ صباحًا.</summary>
    public static async Task<int> CutoffHourAsync(SettingsService settings, CancellationToken ct = default)
    {
        var raw = await settings.GetAsync(SettingsService.SaleCutoffHour, DefaultCutoffHour.ToString(), ct);
        return int.TryParse(raw, out var h) && h >= 0 && h <= 12 ? h : DefaultCutoffHour;
    }

    /// <summary>آخر لحظة بيع مسموحة (UTC) لرحلة انطلاقها departureUtc.</summary>
    public static DateTime DeadlineUtc(DateTime departureUtc, int cutoffHour)
        => Fmt.FromCairo(Fmt.ToCairo(departureUtc).Date.AddDays(1).AddHours(cutoffHour));

    public static bool IsOpen(DateTime departureUtc, int cutoffHour, DateTime nowUtc)
        => nowUtc < DeadlineUtc(departureUtc, cutoffHour);

    /// <summary>رسالة الرفض العربية الموحّدة.</summary>
    public static string ClosedMessage(DateTime departureUtc, int cutoffHour)
        => $"انتهى وقت البيع على هذه الرحلة (انطلاقها {Fmt.DateTime12(departureUtc)} — يُباع عليها حتى {cutoffHour:00}:00 صباح اليوم التالي). تُغلق الرحلة تلقائيًا بعد ذلك؛ لفتحها صحّح موعد الانطلاق أولًا.";

    /// <summary>يغلق الرحلات التي مضى وقت بيعها وما زالت مجدولة — إغلاق لا حذف. يُستدعى من المهمة الخلفية.</summary>
    public static async Task<int> CloseExpiredAsync(CodeBusDbContext db, IAppClock clock, CancellationToken ct = default)
    {
        var settings = new SettingsService(db);
        var cutoff = await CutoffHourAsync(settings, ct);
        var now = clock.UtcNow;
        var candidates = await db.Trips
            .Where(t => t.Status == TripStatus.Scheduled && t.DepartureAtUtc < now.AddDays(-1))
            .ToListAsync(ct);
        var closed = 0;
        foreach (var t in candidates)
        {
            if (IsOpen(t.DepartureAtUtc, cutoff, now)) continue;
            t.Status = TripStatus.Completed;
            closed++;
        }
        if (closed > 0) await db.SaveChangesAsync(ct);
        return closed;
    }
}
