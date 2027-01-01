using CodeBus.Core.Services;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// فحص سلامة تلقائي يومي ٦:٠٠ ص بتوقيت القاهرة، من داخل التطبيق لا من المتصفح.
/// يخزّن نتيجة الفحص (آخر ٣٠) ليُقارنها المالك بالأمس، ولا يرسل أي بريد أو رسالة خارجية.
/// </summary>
public sealed class HealthCheckWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<HealthCheckWorker> _log;

    public HealthCheckWorker(IServiceScopeFactory scopes, ILogger<HealthCheckWorker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch { }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                // قاعدة المالك ٣١ ديسمبر: إغلاق تلقائي للرحلات التي انتهى وقت البيع عليها (إغلاق لا حذف).
                try
                {
                    var db = scope.ServiceProvider.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
                    var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
                    var closed = await SaleWindow.CloseExpiredAsync(db, clock, stoppingToken);
                    if (closed > 0) _log.LogInformation("أُغلقت {Count} رحلة انتهى وقت البيع عليها.", closed);
                }
                catch (Exception ex) { _log.LogWarning(ex, "تعذّر الإغلاق التلقائي للرحلات المنتهية"); }
                var health = scope.ServiceProvider.GetRequiredService<HealthCheckService>();
                var last = await health.LastAsync(HealthCheckService.AutoSource, stoppingToken);
                if (HealthCheckService.ShouldRun(DateTime.UtcNow, last?.RunAtUtc))
                {
                    var snap = await health.RunAndStoreAsync(HealthCheckService.AutoSource, stoppingToken);
                    _log.LogInformation("فحص سلامة تلقائي: {State} (سليم {Ok} · تنبيه {Warn} · خطأ {Fail})", snap.StateName, snap.OkCount, snap.WarnCount, snap.FailCount);
                }
            }
            catch (Exception ex) { _log.LogWarning(ex, "تعذّر تشغيل فحص السلامة التلقائي"); }
            try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch { }
        }
    }
}
