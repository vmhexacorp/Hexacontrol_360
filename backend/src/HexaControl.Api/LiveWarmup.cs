using HexaControl.Core;

namespace HexaControl.Api;

/// <summary>Collects the live tenant snapshot once at startup, in the background, so the first person to open a page does not wait for it.</summary>
public sealed class LiveWarmup(IServiceProvider sp, ILogger<LiveWarmup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var live = sp.GetService<ILivePostureSource>();
        if (live is null) return;
        try
        {
            await live.GetSnapshotAsync(stoppingToken);
            log.LogInformation("Live snapshot warmed up.");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { log.LogWarning("Live warm-up failed ({Type}); the first request will collect instead.", e.GetType().Name); }
    }
}
