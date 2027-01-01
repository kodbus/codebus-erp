using CodeBus.Core.Services;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// البند ٧ (طلب المالك ٢٦ ديسمبر): التقرير الليلي التلقائي.
/// يفحص كل خمس دقائق: إذا جاء وقت التقرير المضبوط في الإعدادات (الافتراضي ١١ مساءً) ولم يُحفظ تقرير اليوم،
/// يبنيه ويحفظه في لوحة إشعارات المالك بلا أي تدخل. زر الحفظ اليدوي باقٍ كما هو.
/// </summary>
public sealed class NightlyReportWorker : BackgroundService
{
    public const string HourKey = "NightlyReportHour";
    public const string LastDayKey = "NightlyReportLastDay";

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<NightlyReportWorker> _log;

    public NightlyReportWorker(IServiceScopeFactory scopes, ILogger<NightlyReportWorker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(40), stoppingToken); } catch { }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
                var nightly = scope.ServiceProvider.GetRequiredService<NightlyReportService>();

                var hourRaw = await settings.GetAsync(HourKey, "23", stoppingToken);
                var hour = int.TryParse(hourRaw, out var h) && h is >= 0 and <= 23 ? h : 23;
                var nowCairo = Fmt.ToCairo(DateTime.UtcNow);
                var today = nowCairo.ToString("yyyy-MM-dd");

                if (nowCairo.Hour >= hour)
                {
                    var last = await settings.GetAsync(LastDayKey, "", stoppingToken);
                    if (last != today)
                    {
                        var report = await nightly.BuildAndStoreAsync(null, stoppingToken);
                        await settings.SetAsync(LastDayKey, today, stoppingToken);
                        _log.LogInformation("التقرير الليلي حُفظ ليوم {Day}", report.DayCairo.ToString("yyyy-MM-dd"));
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "تعذّر إنشاء التقرير الليلي");
            }

            try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); } catch { }
        }
    }
}
