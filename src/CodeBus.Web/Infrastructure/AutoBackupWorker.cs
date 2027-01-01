using CodeBus.Core.Services;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// النسخة الاحتياطية التلقائية: تعمل من داخل التطبيق (لا من المتصفح) فتُؤخذ حتى لو لم يفتح أحد الشاشة.
/// تفحص كل خمس دقائق: إذا مرّت ٢:٠٠ ص بتوقيت القاهرة ولم تُؤخذ نسخة تلقائية اليوم، تأخذها وترفعها إلى Drive.
/// </summary>
public sealed class AutoBackupWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AutoBackupWorker> _log;

    public AutoBackupWorker(IServiceScopeFactory scopes, ILogger<AutoBackupWorker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // مهلة قصيرة بعد الإقلاع حتى تكتمل تهيئة القاعدة والجداول.
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch { }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var auto = scope.ServiceProvider.GetRequiredService<AutoBackupService>();
                var state = await auto.StateAsync(stoppingToken);
                if (AutoBackupService.ShouldRun(DateTime.UtcNow, state.LastUtc))
                {
                    var result = await auto.RunAsync(null, stoppingToken);
                    if (result.Succeeded) _log.LogInformation("{Summary}", result.Value);
                    else _log.LogWarning("النسخة التلقائية لم تُؤخذ: {Error}", result.Error);
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "تعذّر تشغيل النسخة التلقائية");
            }

            try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); } catch { }
        }
    }
}
