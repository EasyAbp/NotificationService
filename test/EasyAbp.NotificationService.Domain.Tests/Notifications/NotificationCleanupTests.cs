using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EasyAbp.NotificationService.EntityFrameworkCore;
using EasyAbp.NotificationService.NotificationInfos;
using EasyAbp.NotificationService.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.Sqlite;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.MultiTenancy.ConfigurationStore;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Xunit;

namespace EasyAbp.NotificationService.Notifications;

public class NotificationCleanupTests : NotificationServiceDomainTestBase
{
    private static readonly Guid SharedTenantId = Guid.NewGuid();
    private static readonly Guid UnreachableTenantId = Guid.NewGuid();
    private static readonly Guid SeparateTenantId = Guid.NewGuid();

    private readonly DateTime _old = DateTime.Now.AddDays(-31);
    private readonly DateTime _recent = DateTime.Now.AddDays(-29);

    private readonly INotificationRepository _notificationRepository;
    private readonly INotificationInfoRepository _notificationInfoRepository;
    private readonly NotificationServiceOptions _options;
    private readonly NotificationCleaner _cleaner;
    private readonly IGuidGenerator _guidGenerator;
    private readonly ICurrentTenant _currentTenant;
    private readonly IDataFilter _dataFilter;

    public NotificationCleanupTests()
    {
        _notificationRepository = GetRequiredService<INotificationRepository>();
        _notificationInfoRepository = GetRequiredService<INotificationInfoRepository>();
        _options = GetRequiredService<IOptions<NotificationServiceOptions>>().Value;
        _cleaner = GetRequiredService<NotificationCleaner>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _dataFilter = GetRequiredService<IDataFilter>();
    }

    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.Configure<AbpDefaultTenantStoreOptions>(options => options.Tenants =
        [
            new TenantConfiguration(SharedTenantId, "shared"),
            new TenantConfiguration(UnreachableTenantId, "unreachable")
                { ConnectionStrings = new ConnectionStrings { Default = "unreachable" } },
            new TenantConfiguration(SeparateTenantId, "separate")
                { ConnectionStrings = new ConnectionStrings { Default = "separate" } }
        ]);

        var hostConnection = CreateDatabaseAndGetConnection();
        var separateConnection = CreateDatabaseAndGetConnection();

        services.Configure<AbpDbContextOptions>(options =>
        {
            options.Configure<NotificationServiceDbContext>(context =>
            {
                switch (context.ConnectionString)
                {
                    case "unreachable":
                        context.DbContextOptions.UseSqlite("Data Source=/missing-directory/unreachable.db");
                        break;
                    case "separate":
                        context.DbContextOptions.UseSqlite(separateConnection);
                        break;
                    default:
                        context.DbContextOptions.UseSqlite(hostConnection);
                        break;
                }
            });
        });
    }

    private static SqliteConnection CreateDatabaseAndGetConnection()
    {
        var connection = new AbpUnitTestSqliteConnection("Data Source=:memory:");
        connection.Open();

        new NotificationServiceDbContext(
            new DbContextOptionsBuilder<NotificationServiceDbContext>().UseSqlite(connection).Options
        ).GetService<IRelationalDatabaseCreator>().CreateTables();

        return connection;
    }

    [Fact]
    public async Task Should_Delete_Nothing_By_Default()
    {
        _options.NotificationRetentionPeriod.ShouldBeNull();
        var info = await CreateInfoAsync(DateTime.Now.AddYears(-10));
        var notification = await CreateAsync(info.Id, DateTime.Now.AddYears(-10));
        var unusedInfo = await CreateInfoAsync(DateTime.Now.AddYears(-10));

        await _cleaner.CleanUpAsync();

        await ShouldRemainAsync([notification.Id], [info.Id, unusedInfo.Id]);
    }

    [Fact]
    public void Should_Reject_A_Period_That_Is_Not_Positive()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => _options.NotificationRetentionPeriod = TimeSpan.Zero);
        Should.Throw<ArgumentOutOfRangeException>(() =>
            _options.NotificationRetentionPeriod = TimeSpan.FromDays(-1));
        _options.NotificationRetentionPeriod.ShouldBeNull();
    }

    [Fact]
    public async Task Should_Delete_Only_Old_Completed_Notifications()
    {
        _options.NotificationRetentionPeriod = TimeSpan.FromDays(30);

        var oldInfo = await CreateInfoAsync(_old);
        await CreateAsync(oldInfo.Id, _old);
        await CreateAsync(oldInfo.Id, _old, success: false);

        // One info is shared by an old and a recently completed notification.
        var sharedInfo = await CreateInfoAsync(_old);
        await CreateAsync(sharedInfo.Id, _old);
        var recent = await CreateAsync(sharedInfo.Id, _recent);

        var pendingInfo = await CreateInfoAsync(_old);
        var pending = await CreateAsync(pendingInfo.Id, null);

        await _cleaner.CleanUpAsync();

        await ShouldRemainAsync([recent.Id, pending.Id], [sharedInfo.Id, pendingInfo.Id]);
    }

    [Fact]
    public async Task Should_Delete_Old_Unused_Notification_Infos_Even_If_Soft_Deleted()
    {
        _options.NotificationRetentionPeriod = TimeSpan.FromDays(30);

        await CreateInfoAsync(_old);
        var softDeleted = await CreateInfoAsync(_old);
        await WithUnitOfWorkAsync(() => _notificationInfoRepository.DeleteAsync(softDeleted.Id));
        var recent = await CreateInfoAsync(_recent);

        await _cleaner.CleanUpAsync();

        await ShouldRemainAsync([], [recent.Id]);
    }

    [Fact]
    public async Task Should_Keep_A_Notification_Until_Its_Retries_Are_Gone()
    {
        _options.NotificationRetentionPeriod = TimeSpan.FromDays(30);

        var info = await CreateInfoAsync(_old);

        var removable1 = await CreateAsync(info.Id, _old, false);
        var removable2 = await CreateAsync(info.Id, _old, false, removable1.Id);
        await CreateAsync(info.Id, _old, true, removable2.Id);

        var kept1 = await CreateAsync(info.Id, _old, false);
        var kept2 = await CreateAsync(info.Id, _old, false, kept1.Id);
        var pendingRetry = await CreateAsync(info.Id, null, retryForNotificationId: kept2.Id);

        await _cleaner.CleanUpAsync();

        await ShouldRemainAsync([kept1.Id, kept2.Id, pendingRetry.Id], [info.Id]);
    }

    [Fact]
    public async Task Should_Delete_In_Several_Batches()
    {
        _options.NotificationRetentionPeriod = TimeSpan.FromDays(30);

        var infos = Enumerable.Range(0, 1100).Select(_ => NewInfo(_old)).ToList();
        var notifications = infos.Select(x => NewNotification(x.Id, _old)).ToList();
        await WithUnitOfWorkAsync(async () =>
        {
            await _notificationInfoRepository.InsertManyAsync(infos);
            await _notificationRepository.InsertManyAsync(notifications);
        });

        await _cleaner.CleanUpAsync();

        await ShouldRemainAsync([], []);
    }

    [Fact]
    public async Task Should_Clean_Host_And_All_Tenants_Even_If_A_Tenant_Database_Is_Unreachable()
    {
        _options.NotificationRetentionPeriod = TimeSpan.FromDays(30);

        // The last one is a tenant that does not exist any more.
        foreach (var tenantId in new Guid?[] { null, SharedTenantId, SeparateTenantId, Guid.NewGuid() })
        {
            using (_currentTenant.Change(tenantId))
            {
                var info = await CreateInfoAsync(_old);
                await CreateAsync(info.Id, _old);
                var recent = await CreateAsync(info.Id, _recent);
                var unusedInfo = await CreateInfoAsync(_old);

                await ShouldRemainAsync(null, [info.Id, unusedInfo.Id]);

                recent.TenantId.ShouldBe(tenantId);
            }
        }

        await _cleaner.CleanUpAsync();

        // Host, shared and removed tenants.
        await CountShouldBeAsync(3);

        using (_currentTenant.Change(SeparateTenantId))
        {
            await CountShouldBeAsync(1);
        }
    }

    [Fact]
    public async Task Worker_Should_Run_Soon_After_Start_And_Only_With_The_Lock()
    {
        _options.NotificationRetentionPeriod = TimeSpan.FromDays(30);

        await CreateInfoAsync(_old);

        var distributedLock = GetRequiredService<IAbpDistributedLock>();
        var worker = new TestWorker(GetRequiredService<AbpAsyncTimer>(), GetRequiredService<IServiceScopeFactory>(),
            distributedLock) { LazyServiceProvider = GetRequiredService<IAbpLazyServiceProvider>() };

        worker.Period.ShouldBe((int)TimeSpan.FromDays(1).TotalMilliseconds);

        await using (await distributedLock.TryAcquireAsync(NotificationCleanupWorker.DistributedLockName))
        {
            await worker.RunAsync(ServiceProvider);
            await CountInfosShouldBeAsync(1);
        }

        await worker.StartAsync();
        await worker.FirstRun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await worker.StopAsync();

        worker.Period.ShouldBe((int)TimeSpan.FromDays(1).TotalMilliseconds);
        await CountInfosShouldBeAsync(0);
    }

    private NotificationInfo NewInfo(DateTime creationTime)
    {
        var info = new NotificationInfo(_guidGenerator.Create(), _currentTenant.Id);
        ObjectHelper.TrySetProperty(info, x => x.CreationTime, () => creationTime);
        return info;
    }

    private Notification NewNotification(Guid infoId, DateTime? completionTime, bool success = true,
        Guid? retryForNotificationId = null)
    {
        var notification = new Notification(
            _guidGenerator.Create(), _currentTenant.Id, Guid.NewGuid(), "user", infoId, "Test");

        ObjectHelper.TrySetProperty(notification, x => x.CreationTime, () => _old);
        ObjectHelper.TrySetProperty(notification, x => x.RetryForNotificationId, () => retryForNotificationId);

        if (completionTime.HasValue)
        {
            var clock = Substitute.For<IClock>();
            clock.Now.Returns(completionTime.Value);
            notification.SetResult(clock, success, success ? null : "failed");
        }

        return notification;
    }

    private async Task<NotificationInfo> CreateInfoAsync(DateTime creationTime)
    {
        var info = NewInfo(creationTime);
        await WithUnitOfWorkAsync(() => _notificationInfoRepository.InsertAsync(info));
        return info;
    }

    private async Task<Notification> CreateAsync(Guid infoId, DateTime? completionTime, bool success = true,
        Guid? retryForNotificationId = null)
    {
        var notification = NewNotification(infoId, completionTime, success, retryForNotificationId);
        await WithUnitOfWorkAsync(() => _notificationRepository.InsertAsync(notification));
        return notification;
    }

    /// <summary>
    /// Checks the rows of the current tenant, including the soft-deleted ones.
    /// </summary>
    private async Task ShouldRemainAsync(Guid[] notificationIds, Guid[] infoIds)
    {
        using (_dataFilter.Disable<ISoftDelete>())
        {
            await WithUnitOfWorkAsync(async () =>
            {
                if (notificationIds is not null)
                {
                    (await _notificationRepository.GetListAsync()).Select(x => x.Id)
                        .ShouldBe(notificationIds, ignoreOrder: true);
                }

                (await _notificationInfoRepository.GetListAsync()).Select(x => x.Id)
                    .ShouldBe(infoIds, ignoreOrder: true);
            });
        }
    }

    /// <summary>
    /// Checks the rows of the whole database, one used info per remaining notification.
    /// </summary>
    private async Task CountShouldBeAsync(int count)
    {
        using (_dataFilter.Disable<ISoftDelete>())
        using (_dataFilter.Disable<IMultiTenant>())
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var notifications = await _notificationRepository.GetListAsync();
                notifications.Count.ShouldBe(count);
                (await _notificationInfoRepository.GetListAsync()).Select(x => x.Id)
                    .ShouldBe(notifications.Select(x => x.NotificationInfoId), ignoreOrder: true);
            });
        }
    }

    private async Task CountInfosShouldBeAsync(int count)
    {
        (await WithUnitOfWorkAsync(() => _notificationInfoRepository.GetCountAsync())).ShouldBe(count);
    }

    [DisableConventionalRegistration]
    private class TestWorker : NotificationCleanupWorker
    {
        public TaskCompletionSource FirstRun { get; } = new();

        protected override TimeSpan StartDelay => TimeSpan.FromMilliseconds(50);

        public TestWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory,
            IAbpDistributedLock distributedLock) : base(timer, serviceScopeFactory, distributedLock)
        {
        }

        public Task RunAsync(IServiceProvider serviceProvider)
        {
            return base.DoWorkAsync(new PeriodicBackgroundWorkerContext(serviceProvider));
        }

        protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
        {
            await base.DoWorkAsync(workerContext);
            FirstRun.TrySetResult();
        }
    }
}

public abstract class NotificationCleanupRegistrationTests : NotificationServiceDomainTestBase
{
    protected readonly IBackgroundWorkerManager WorkerManager = Substitute.For<IBackgroundWorkerManager>();

    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.AddSingleton(WorkerManager);
    }

    public class WithoutPeriod : NotificationCleanupRegistrationTests
    {
        [Fact]
        public void Should_Not_Add_The_Worker()
        {
            WorkerManager.DidNotReceive()
                .AddAsync(Arg.Any<NotificationCleanupWorker>(), Arg.Any<CancellationToken>());
        }
    }

    public class WithPeriod : NotificationCleanupRegistrationTests
    {
        protected override void AfterAddApplication(IServiceCollection services)
        {
            base.AfterAddApplication(services);
            services.Configure<NotificationServiceOptions>(options =>
                options.NotificationRetentionPeriod = TimeSpan.FromDays(30));
        }

        [Fact]
        public void Should_Add_The_Worker()
        {
            WorkerManager.Received(1)
                .AddAsync(Arg.Any<NotificationCleanupWorker>(), Arg.Any<CancellationToken>());
        }
    }
}
