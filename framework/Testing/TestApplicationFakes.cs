using Larasharp.Framework.Support;

namespace Larasharp.Framework.Testing;

internal sealed class TestApplicationFakes : IDisposable
{
    public QueueFake? Queue { get; private set; }
    public MailFake? Mail { get; private set; }
    public NotificationFake? Notifications { get; private set; }
    public EventFake? Events { get; private set; }
    public BroadcastFake? Broadcast { get; private set; }
    public CacheFake? Cache { get; private set; }
    public FilesystemFake? Storage { get; private set; }
    public FakeHttpClient? Http { get; private set; }
    public ProcessFake? Process { get; private set; }

    public void RegisterAll(TestApplicationBuilder builder, IServiceCollection services, Clock clock)
    {
        if (builder.FakeQueueEnabled)
            Queue = QueueFake.Register(services, builder.QueueRegistry);
        if (builder.FakeMailEnabled)
            Mail = MailFake.Register(services);
        if (builder.FakeNotificationsEnabled)
            Notifications = NotificationFake.Register(services);
        if (builder.FakeEventsEnabled)
            Events = EventFake.Register(services, builder.FakeEventTypes);
        if (builder.FakeBroadcastEnabled)
            Broadcast = BroadcastFake.Register(services);
        if (builder.FakeCacheEnabled)
            Cache = CacheFake.Register(services, clock);
        if (builder.FakeStorageEnabled)
            Storage = FilesystemFake.Register(services);
        if (builder.FakeHttpEnabled)
        {
            Http = FakeHttpClient.Register(services, clock);
            builder.ConfigureHttpFake?.Invoke(Http);
        }
        if (builder.FakeProcessEnabled)
        {
            Process = ProcessFake.Register(services);
            builder.ConfigureProcessFake?.Invoke(Process);
        }
    }

    public void Dispose()
    {
        Cache?.Dispose();
        Http?.Dispose();
    }
}
