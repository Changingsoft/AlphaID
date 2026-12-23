namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 配额执行后台消费者：从队列读取任务，在独立 DI scope 中调用
/// <see cref="IRadiusEnforcementProcessor"/> 执行断开 / 限速。
/// </summary>
public sealed class RadiusEnforcementHostedService(
    IServiceScopeFactory scopeFactory,
    IRadiusEnforcementQueue queue,
    ILogger<RadiusEnforcementHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (RadiusEnforcementJob job in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                    IRadiusEnforcementProcessor processor = scope.ServiceProvider.GetRequiredService<IRadiusEnforcementProcessor>();
                    await processor.ProcessAsync(job, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 任务失败不阻塞队列后续任务；超时占用由巡检回收重试。
                    logger.LogError(ex, "处理配额执行任务失败（Subject={SubjectId}, Period={PeriodKey}）。",
                        job.SubjectId, job.PeriodKey);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
