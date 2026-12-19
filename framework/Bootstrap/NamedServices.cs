using Larasharp.Platform.Configuration;
using Larasharp.Platform.Logging;
using Larasharp.Platform.Support;

namespace Larasharp.Platform.Bootstrap;

public sealed record NamedServices<TCache, TQueue, TStorage, TMail, TNotify, TEvent>(
    Clock Clock, Log Log, TCache Cache, TQueue Queue, TStorage Storage,
    TMail Mail, TNotify Notify, TEvent Event, ApplicationOptions Config);
