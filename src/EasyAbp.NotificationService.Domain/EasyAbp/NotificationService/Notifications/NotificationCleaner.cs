using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EasyAbp.NotificationService.NotificationInfos;
using EasyAbp.NotificationService.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Services;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace EasyAbp.NotificationService.Notifications;

/// <summary>
/// Permanently deletes the notifications whose <see cref="NotificationServiceOptions.NotificationRetentionPeriod"/>
/// has passed, and the notification infos that no notification uses any more.
/// </summary>
public class NotificationCleaner : DomainService
{
    protected virtual int BatchSize => 500;

    protected NotificationServiceOptions Options { get; }
    protected INotificationRepository NotificationRepository { get; }
    protected INotificationInfoRepository NotificationInfoRepository { get; }
    protected ITenantStore TenantStore { get; }
    protected IDataFilter DataFilter { get; }
    protected IUnitOfWorkManager UnitOfWorkManager { get; }

    public NotificationCleaner(
        IOptions<NotificationServiceOptions> options,
        INotificationRepository notificationRepository,
        INotificationInfoRepository notificationInfoRepository,
        ITenantStore tenantStore,
        IDataFilter dataFilter,
        IUnitOfWorkManager unitOfWorkManager)
    {
        Options = options.Value;
        NotificationRepository = notificationRepository;
        NotificationInfoRepository = notificationInfoRepository;
        TenantStore = tenantStore;
        DataFilter = dataFilter;
        UnitOfWorkManager = unitOfWorkManager;
    }

    public virtual async Task CleanUpAsync(CancellationToken cancellationToken = default)
    {
        if (Options.NotificationRetentionPeriod is null)
        {
            return;
        }

        var threshold = Clock.Now - Options.NotificationRetentionPeriod.Value;

        // The whole host database is cleaned at once, including the rows of tenants that share it or no longer exist.
        using (DataFilter.Disable<IMultiTenant>())
        {
            await TryCleanUpDatabaseAsync(null, threshold, cancellationToken);
        }

        // It finds something only for the tenants that have their own database.
        foreach (var tenant in await TenantStore.GetListAsync())
        {
            await TryCleanUpDatabaseAsync(tenant.Id, threshold, cancellationToken);
        }
    }

    protected virtual async Task TryCleanUpDatabaseAsync(Guid? tenantId, DateTime threshold,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using (CurrentTenant.Change(tenantId))
            // NotificationInfo is soft-deleted, those rows should be removed as well.
            using (DataFilter.Disable<ISoftDelete>())
            {
                var notificationCount = await RepeatAsync(
                    () => DeleteNotificationsAsync(threshold, cancellationToken), cancellationToken);

                var notificationInfoCount = await RepeatAsync(
                    () => DeleteUnusedNotificationInfosAsync(threshold, cancellationToken), cancellationToken);

                if (notificationCount > 0 || notificationInfoCount > 0)
                {
                    Logger.LogInformation(
                        "Deleted {NotificationCount} old notifications and {NotificationInfoCount} unused notification infos (tenant: {TenantId}).",
                        notificationCount, notificationInfoCount, tenantId);
                }
            }
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // A failure, e.g. an unreachable tenant database, should not stop the cleanup of the others.
            Logger.LogError(e, "Failed to clean up the old notifications (tenant: {TenantId}).", tenantId);
        }
    }

    /// <summary>
    /// Runs the batch, each time in a new unit of work, until it has nothing left to delete.
    /// </summary>
    protected virtual async Task<int> RepeatAsync(Func<Task<int>> batch, CancellationToken cancellationToken)
    {
        var total = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var uow = UnitOfWorkManager.Begin(requiresNew: true);

            var count = await batch();

            await uow.CompleteAsync(cancellationToken);

            if (count == 0)
            {
                return total;
            }

            total += count;
        }
    }

    protected virtual async Task<int> DeleteNotificationsAsync(DateTime threshold, CancellationToken cancellationToken)
    {
        var notifications = await NotificationRepository.GetQueryableAsync();

        // A notification stays until its retries are gone, so RetryForNotificationId never refers to a missing one.
        // The older notifications of a retry chain are therefore deleted by the next batches.
        var ids = await AsyncExecuter.ToListAsync(notifications
            .Where(x => x.CompletionTime != null && x.CompletionTime < threshold)
            .Where(x => !notifications.Any(retry => retry.RetryForNotificationId == x.Id))
            .OrderBy(x => x.CompletionTime)
            .Select(x => x.Id)
            .Take(BatchSize), cancellationToken);

        if (ids.Count > 0)
        {
            await NotificationRepository.DeleteDirectAsync(x => ids.Contains(x.Id), cancellationToken);
        }

        return ids.Count;
    }

    protected virtual async Task<int> DeleteUnusedNotificationInfosAsync(DateTime threshold,
        CancellationToken cancellationToken)
    {
        var notifications = await NotificationRepository.GetQueryableAsync();
        var notificationInfos = await NotificationInfoRepository.GetQueryableAsync();

        // The creation time protects a new notification info whose notifications have not been inserted yet.
        var ids = await AsyncExecuter.ToListAsync(notificationInfos
            .Where(x => x.CreationTime < threshold)
            .Where(x => !notifications.Any(notification => notification.NotificationInfoId == x.Id))
            .OrderBy(x => x.CreationTime)
            .Select(x => x.Id)
            .Take(BatchSize), cancellationToken);

        if (ids.Count > 0)
        {
            await NotificationInfoRepository.DeleteDirectAsync(x => ids.Contains(x.Id), cancellationToken);
        }

        return ids.Count;
    }
}
