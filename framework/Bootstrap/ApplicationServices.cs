using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Typed, lazy access to the services owned by the current dependency injection scope.</summary>
public sealed class ApplicationServices(IServiceProvider services)
{
    internal IServiceProvider Provider => services;
    public Clock Clock => services.GetRequiredService<Clock>();
    public IContextRepository Context => services.GetRequiredService<IContextRepository>();
    public Log Log => services.GetRequiredService<Log>();
    public CacheStore Cache => services.GetRequiredService<CacheStore>();
    public IDatabaseManager Database => services.GetRequiredService<IDatabaseManager>();
    public QueueManager Queue => services.GetRequiredService<QueueManager>();
    public StorageDisk Storage => services.GetRequiredService<StorageDisk>();
    public IMailTransport Mail => services.GetRequiredService<IMailTransport>();
    public Notifier Notify => services.GetRequiredService<Notifier>();
    public IEventDispatcher Event => services.GetRequiredService<IEventDispatcher>();
    public IBroadcaster Broadcast => services.GetRequiredService<IBroadcaster>();
    public IEncrypter Crypt => services.GetRequiredService<IEncrypter>();
    public IHashManager Hash => services.GetRequiredService<IHashManager>();
    public IAuthManager Auth => services.GetRequiredService<IAuthManager>();
    public IProcessFactory Process => services.GetRequiredService<IProcessFactory>();
    public ApplicationOptions Config => services.GetRequiredService<ApplicationOptions>();
}
