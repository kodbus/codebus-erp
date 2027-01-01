using CodeBus.Core.Services;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// البند ٣ (أمر المالك ٣١ ديسمبر): وضع القراءة فقط التلقائي.
/// بعد أن ينتهي اليوم (بعد منتصف الليل بتوقيت القاهرة) يفحص يوم الأمس كل عشر دقائق حتى السابعة صباحًا:
/// إن اتفق حسابان مستقلان على نفس الفرق وتكرّر في فحص سابق بعد ٣٠ دقيقة، يُغلق البيع على ذلك المكتب.
/// لا يُغلق شيئًا على مكتب سليم، ولا يمسّ القراءة والطباعة.
/// </summary>
public sealed class ReadOnlyModeWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ReadOnlyModeWorker> _log;

    public ReadOnlyModeWorker(IServiceScopeFactory scopes, ILogger<ReadOnlyModeWorker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(90), stoppingToken); } catch { }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var nowCairo = Fmt.ToCairo(DateTime.UtcNow);
                // نافذة الفحص: من ٠٠:٣٠ إلى ٠٧:٠٠ بتوقيت القاهرة — يوم مكتمل، وقبل ساعة العمل.
                var inWindow = (nowCairo.Hour == 0 && nowCairo.Minute >= 30) || (nowCairo.Hour is >= 1 and < 7);
                if (inWindow)
                {
                    using var scope = _scopes.CreateScope();
                    var svc = scope.ServiceProvider.GetRequiredService<ReadOnlyModeService>();
                    var yesterday = nowCairo.Date.AddDays(-1);
                    var results = await svc.EvaluateDayAsync(yesterday, stoppingToken);
                    var activated = results.Where(r => r.Activated).Select(r => r.OfficeName).ToList();
                    if (activated.Count > 0)
                        _log.LogInformation("وضع قراءة فقط أُغلق على: {Offices}", string.Join("، ", activated));
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "تعذّر فحص وضع القراءة فقط");
            }

            try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch { }
        }
    }
}
