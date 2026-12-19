using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Bootstrap;

public sealed record NamedServices<TCache, TQueue, TStorage, TMail, TNotify, TEvent>(
    Clock Clock, Log Log, TCache Cache, TQueue Queue, TStorage Storage,
    TMail Mail, TNotify Notify, TEvent Event, ApplicationOptions Config);
