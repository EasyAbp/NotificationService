using System.Threading.Tasks;
using EasyAbp.NotificationService.Notifications;
using EasyAbp.NotificationService.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Domain;
using Volo.Abp.Modularity;
using Volo.Abp.Threading;
using Volo.Abp.Users;

namespace EasyAbp.NotificationService
{
    [DependsOn(
        typeof(AbpDddDomainModule),
        typeof(AbpBackgroundJobsAbstractionsModule),
        typeof(AbpBackgroundWorkersModule),
        typeof(AbpDistributedLockingAbstractionsModule),
        typeof(AbpUsersAbstractionModule),
        typeof(NotificationServiceDomainSharedModule)
    )]
    public class NotificationServiceDomainModule : AbpModule
    {
        public override void OnApplicationInitialization(ApplicationInitializationContext context)
        {
            AsyncHelper.RunSync(() => OnApplicationInitializationAsync(context));
        }

        public override async Task OnApplicationInitializationAsync(ApplicationInitializationContext context)
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<NotificationServiceOptions>>().Value;

            if (options.NotificationRetentionPeriod.HasValue)
            {
                await context.AddBackgroundWorkerAsync<NotificationCleanupWorker>();
            }
        }
    }
}
