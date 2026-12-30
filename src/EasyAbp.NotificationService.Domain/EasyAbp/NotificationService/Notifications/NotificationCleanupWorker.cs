using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Threading;

namespace EasyAbp.NotificationService.Notifications;

public class NotificationCleanupWorker : AsyncPeriodicBackgroundWorkerBase
{
    public const string DistributedLockName = "EasyAbp.NotificationService.NotificationCleanup";

    protected virtual TimeSpan StartDelay => TimeSpan.FromMinutes(1);

    protected virtual TimeSpan CleanupInterval => TimeSpan.FromDays(1);

    protected IAbpDistributedLock DistributedLock { get; }

    public NotificationCleanupWorker(
        AbpAsyncTimer timer,
        IServiceScopeFactory serviceScopeFactory,
        IAbpDistributedLock distributedLock) : base(timer, serviceScopeFactory)
    {
        DistributedLock = distributedLock;
        Timer.Period = (int)CleanupInterval.TotalMilliseconds;
    }

    public override async Task StartAsync(CancellationToken cancellationToken = default)
    {
        // The timer reads the period when it starts and after each run. So the first run comes soon after the start,
        // even if the application never lives as long as the interval.
        Timer.Period = (int)StartDelay.TotalMilliseconds;
        await base.StartAsync(cancellationToken);
        Timer.Period = (int)CleanupInterval.TotalMilliseconds;
    }

    protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
    {
        await using var handle = await DistributedLock.TryAcquireAsync(
            DistributedLockName, cancellationToken: workerContext.CancellationToken);

        if (handle is null)
        {
            Logger.LogDebug("Skipped the notification cleanup, another instance is running it.");
            return;
        }

        await workerContext.ServiceProvider.GetRequiredService<NotificationCleaner>()
            .CleanUpAsync(workerContext.CancellationToken);
    }
}
