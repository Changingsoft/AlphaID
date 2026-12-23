using Microsoft.Extensions.Options;

namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 周期巡检后台服务：按 <see cref="RadiusServerOptions.MaintenanceIntervalSeconds"/> 周期调用
/// <see cref="IRadiusMaintenanceService"/>（启动后立即执行一轮）。
/// </summary>
public sealed class RadiusMaintenanceHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<RadiusServerOptions> options,
    ILogger<RadiusMaintenanceHostedService> logger) : BackgroundService
{
    private readonly int _intervalSeconds = Math.Max(5, options.Value.MaintenanceIntervalSeconds);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                    IRadiusMaintenanceService maintenance = scope.ServiceProvider.GetRequiredService<IRadiusMaintenanceService>();
                    await maintenance.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "RADIUS 周期巡检执行失败。");
                }

                await Task.Delay(TimeSpan.FromSeconds(_intervalSeconds), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
