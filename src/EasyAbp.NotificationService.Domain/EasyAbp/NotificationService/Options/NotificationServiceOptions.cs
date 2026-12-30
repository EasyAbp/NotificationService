using System;

namespace EasyAbp.NotificationService.Options;

public class NotificationServiceOptions
{
    private TimeSpan? _notificationRetentionPeriod;

    public NotificationServiceProviderConfigurations Providers { get; set; } = new();

    /// <summary>
    /// How long a notification is kept after its completion time. A background worker permanently deletes older ones,
    /// together with the notification infos that are no longer used.
    /// Default: null, which means that nothing is ever deleted.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public TimeSpan? NotificationRetentionPeriod
    {
        get => _notificationRetentionPeriod;
        set => _notificationRetentionPeriod = value is null || value > TimeSpan.Zero
            ? value
            : throw new ArgumentOutOfRangeException(nameof(NotificationRetentionPeriod), value,
                "The retention period must be positive. Use null to keep the notifications forever.");
    }
}
