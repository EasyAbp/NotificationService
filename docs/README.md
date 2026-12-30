# NotificationService

[![ABP version](https://img.shields.io/badge/dynamic/xml?style=flat-square&color=yellow&label=abp&query=%2F%2FProject%2FPropertyGroup%2FAbpVersion&url=https%3A%2F%2Fraw.githubusercontent.com%2FEasyAbp%2FNotificationService%2Fmaster%2FDirectory.Build.props)](https://abp.io)
[![NuGet](https://img.shields.io/nuget/v/EasyAbp.NotificationService.Domain.Shared.svg?style=flat-square)](https://www.nuget.org/packages/EasyAbp.NotificationService.Domain.Shared)
[![NuGet Download](https://img.shields.io/nuget/dt/EasyAbp.NotificationService.Domain.Shared.svg?style=flat-square)](https://www.nuget.org/packages/EasyAbp.NotificationService.Domain.Shared)
[![Discord online](https://badgen.net/discord/online-members/xyg8TrRa27?label=Discord)](https://discord.gg/xyg8TrRa27)
[![GitHub stars](https://img.shields.io/github/stars/EasyAbp/NotificationService?style=social)](https://www.github.com/EasyAbp/NotificationService)

An integrated user notification service Abp module, supporting email, SMS, PM, and more other methods.

## Installation

1. Install the following NuGet packages. ([see how](https://github.com/EasyAbp/EasyAbpGuide/blob/master/docs/How-To.md#add-nuget-packages))

    * EasyAbp.NotificationService.Application
    * EasyAbp.NotificationService.Application.Contracts
    * EasyAbp.NotificationService.Domain
    * EasyAbp.NotificationService.Domain.Shared
    * EasyAbp.NotificationService.EntityFrameworkCore
    * EasyAbp.NotificationService.HttpApi
    * EasyAbp.NotificationService.HttpApi.Client
    * (Optional) EasyAbp.NotificationService.MongoDB
    * (Optional) EasyAbp.NotificationService.Web
    * (Optional) EasyAbp.NotificationService.Provider.Mailing
    * (Optional) EasyAbp.NotificationService.Provider.PrivateMessaging
    * (Optional) EasyAbp.NotificationService.Provider.Sms
    * (Optional) EasyAbp.NotificationService.Provider.WeChatOfficial

1. Add `DependsOn(typeof(NotificationServiceXxxModule))` attribute to configure the module dependencies. ([see how](https://github.com/EasyAbp/EasyAbpGuide/blob/master/docs/How-To.md#add-module-dependencies))

1. Add `builder.ConfigureNotificationService();` to the `OnModelCreating()` method in **MyProjectMigrationsDbContext.cs**.

1. Add EF Core migrations and update your database. See: [ABP document](https://docs.abp.io/en/abp/latest/Tutorials/Part-1?UI=MVC&DB=EF#add-database-migration).

## Usage

You can create a notification using a notification factory or manually.

### Create with Notification Factory

1. Create a factory.
    ```csharp
    public class UserWelcomeNotificationFactory
        : NotificationFactory<UserWelcomeNotificationDataModel, CreateSmsNotificationEto>, ITransientDependency
    {
        public override async Task<CreateSmsNotificationEto> CreateAsync(
            UserWelcomeNotificationDataModel model, IEnumerable<Guid> userIds)
        {
            var text = $"Hello, {model.UserName}, here is a gift card code for you: {model.GiftCardCode}";

            return new CreateSmsNotificationEto(CurrentTenant.Id, userIds, text, new Dictionary<string, object>());
        }
    }
    ```

2. Use the factory to create a notification and publish it.
    ```csharp
    var eto = await userWelcomeNotificationFactory.CreateAsync(
        model: new UserWelcomeNotificationDataModel(userData.UserName, giftCardCode),
        userId: userData.Id
    );

    // use the distributed event bus to create notifications and send them in the background
    await distributedEventBus.PublishAsync(eto);
    // or use the integration service to create notifications and send them in the background
    var notifications = await notificationIntegrationService.CreateAsync(eto);
    // or use the integration service to create notifications and send it them immediately
    var notifications = await notificationIntegrationService.QuickSendAsync(eto);
    ```

### Create Manually

Publish the notification.

```csharp
await distributedEventBus.PublishAsync(
    new CreateEmailNotificationEto(CurrentTenant.Id, userIds, subject, body));
```

![Notifications](/docs/images/Notifications.png)

## Delete Old Notifications

Notifications are kept forever by default. To delete the old ones, set a retention period in the application that should run the cleanup:

```csharp
Configure<NotificationServiceOptions>(options =>
{
    options.NotificationRetentionPeriod = TimeSpan.FromDays(180);
});
```

A background worker then runs about one minute after the application starts, and once a day after that. It cleans the host database and the databases of all tenants:

* It deletes a notification when its `CompletionTime` is older than the period, whether it succeeded or failed. A notification without a `CompletionTime` is still pending and is never deleted.
* It keeps a notification as long as another one refers to it with `RetryForNotificationId`.
* It deletes a notification info when it is older than the period and no notification uses it any more.
* **The rows are permanently deleted**, not soft-deleted, and no entity events are published for them.
* A zero or negative period throws an exception when the application starts.

Notes:

* If you run more than one instance, configure a [distributed lock provider](https://abp.io/docs/latest/framework/infrastructure/distributed-locking). The default one works only within a single process.
* The worker does not run if `AbpBackgroundWorkerOptions.IsEnabled` is `false`. With the Hangfire or Quartz integration, the scheduler decides when the daily run starts.
* The cleanup needs the EF Core integration, since the MongoDB package does not implement the repositories yet.

## Providers

* Mailing
* PrivateMessaging
* Sms
* [WeChatOfficial](/docs/WeChatOfficial.md)

## Q&A

### How to Change User's Email Address and Phone Number Info Source

You can override the [IdentityUserEmailAddressProvider](https://github.com/EasyAbp/NotificationService/blob/master/providers/Mailing/EasyAbp.NotificationService.Provider.Mailing/EasyAbp/NotificationService/Provider/Mailing/IdentityUserEmailAddressProvider.cs) and the [IdentityUserPhoneNumberProvider](https://github.com/EasyAbp/NotificationService/blob/master/providers/Sms/EasyAbp.NotificationService.Provider.Sms/EasyAbp/NotificationService/Provider/Sms/IdentityUserPhoneNumberProvider.cs).

### How to Use a Dynamic Notification Content Template

You can use the [ABP Text Templating](https://docs.abp.io/en/abp/latest/Text-Templating) feature, see the [demo](https://github.com/EasyAbp/NotificationService/blob/master/providers/Mailing/EasyAbp.NotificationService.Provider.Mailing.Test/EasyAbp/NotificationService/Provider/Mailing/UserWelcomeNotifications/UserWelcomeNotificationFactory.cs).

## Road map

- [x] Private messaging notification provider.
- [x] WeChat official template message notification provider.
- [ ] WeChat mini-program subscribe message notification provider.
- [ ] Notification management UI.
