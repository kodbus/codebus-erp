using CodeBus.Core.Services;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// ترحيل تلقائي: كل خمس ثوانٍ يُرحَّل أي حركة خزينة جديدة إلى اليومية (بمفتاح منع الازدواج)،
/// فتُصبح القاعدة «لا حركة بلا قيد» تلقائية دون أي زر.
/// </summary>
public sealed class TreasuryPostingWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<TreasuryPostingWorker> _log;

    public TreasuryPostingWorker(IServiceScopeFactory scopes, ILogger<TreasuryPostingWorker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var posting = scope.ServiceProvider.GetRequiredService<TreasuryPostingService>();
                var n = await posting.PostPendingAsync(null, stoppingToken);
                if (n > 0) _log.LogInformation("ترحيل تلقائي: {Count} حركة خزينة إلى اليومية", n);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "تعذّر الترحيل التلقائي لحركة خزينة");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch { }
        }
    }
}
