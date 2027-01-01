using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// مزامنة eTrack في الخلفية (أمر المالك ٢٧ ديسمبر): كل دورة تقرأ الإعداد، فإن كان الربط مفعّلًا
/// تزامن آخر موقع لكل جهاز. لا تعمل إطلاقًا إن كان الربط معطّلًا، وتتوقف عند خطأ صلاحية 10007.
/// </summary>
public class ETrackWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ETrackWorker> _log;

    public ETrackWorker(IServiceScopeFactory scopes, ILogger<ETrackWorker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var minutes = 5;
            try
            {
                using var scope = _scopes.CreateScope();
                var settings = scope.ServiceProvider.GetRequiredService<ETrackSettingsService>();
                var cfg = await settings.GetAsync(stoppingToken);
                minutes = cfg.PollMinutes;
                if (cfg.Enabled && cfg.HasPassword)
                {
                    var svc = scope.ServiceProvider.GetRequiredService<ETrackService>();
                    var r = await svc.SyncAsync(stoppingToken);
                    if (!r.Succeeded)
                    {
                        _log.LogWarning("eTrack sync: {Error} ({Code})", r.Error, r.Code);
                        await NotifyProviderDownAsync(scope.ServiceProvider, stoppingToken);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "eTrack worker cycle failed");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 60)), stoppingToken); }
            catch (TaskCanceledException) { break; }
        }
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر: تنبيه واحد للمالك عند توقف المصدر (مزامنة متوقفة أكثر من ١٥ دقيقة أو خطأ صلاحية)،
    /// ولا يتكرر كل دورة: يُرسل مرة واحدة لكل انقطاع، ويُعاد التسليح بعد أول مزامنة ناجحة فقط.
    /// </summary>
    private static async Task NotifyProviderDownAsync(IServiceProvider sp, CancellationToken ct)
    {
        try
        {
            var clock = sp.GetRequiredService<IAppClock>();
            var db = sp.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
            var settings = sp.GetRequiredService<ETrackSettingsService>();
            var cfg = await settings.GetAsync(ct);
            var provider = ETrackService.ProviderStatus(cfg, clock.UtcNow);
            if (!provider.Down) return;
            const string title = "توقف قراءة المواقع من مزوّد التتبع";
            // التسليح: لا تنبيه جديد إن كان هناك تنبيه سابق بعد آخر مزامنة ناجحة.
            var since = provider.LastSuccessUtc ?? clock.UtcNow.AddHours(-12);
            var already = await db.OwnerNotifications.AsNoTracking()
                .AnyAsync(n => n.Kind == "etrack" && n.Title == title && n.AtUtc >= since, ct);
            if (already) return;
            var detail = (provider.Reason ?? "سبب غير معروف")
                + (provider.LastSuccessUtc is null ? " · لم تنجح أي مزامنة بعد." : $" · آخر مزامنة ناجحة: {Fmt.DateTime12(provider.LastSuccessUtc.Value)}.")
                + " · المواقع المعروضة «آخر قراءة» وليست حالة حيّة حتى تعود المزامنة.";
            await new NotificationService(db, clock).RaiseAsync("etrack", title, detail, ct);
            await db.SaveChangesAsync(ct);
        }
        catch { /* التنبيه لا يُسقط دورة المزامنة */ }
    }
}
