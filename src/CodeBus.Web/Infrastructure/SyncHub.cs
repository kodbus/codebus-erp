using Microsoft.AspNetCore.SignalR;

namespace CodeBus.Web.Infrastructure;

/// <summary>قناة البثّ الفوري: تُبلغ كل المتصفحات المفتوحة بعد أي كتابة ناجحة (طلب المالك: نفس الثانية).</summary>
public class SyncHub : Hub
{
}

/// <summary>
/// يراقب بصمة التغيير في قاعدة البيانات كل 100 مللي ثانية ويبثّها للمتصلين.
/// البثّ من داخل العملية نفسها، فزمن الوصول للمتصفح أقل من نصف ثانية.
/// </summary>
public sealed class RevisionBroadcaster : BackgroundService
{
    private readonly IHubContext<SyncHub> _hub;
    private readonly ILogger<RevisionBroadcaster> _log;

    public RevisionBroadcaster(IHubContext<SyncHub> hub, ILogger<RevisionBroadcaster> log)
    {
        _hub = hub; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long last = CodeBus.Core.Data.CodeBusDbContext.Revision;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = CodeBus.Core.Data.CodeBusDbContext.Revision;
                if (now != last)
                {
                    last = now;
                    await _hub.Clients.All.SendAsync("changed", now, stoppingToken);
                }
                await Task.Delay(100, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _log.LogWarning(ex, "revision broadcast failed"); await Task.Delay(500, stoppingToken); }
        }
    }
}
