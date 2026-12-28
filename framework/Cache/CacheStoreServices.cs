using Larasharp.Framework.Foundation.Isolation;

namespace Larasharp.Framework.Cache;

/// <summary>What a store of the application has, and a store that code creates by itself does not have.</summary>
internal sealed record CacheStoreServices(IsolationGuard Guard, ScopedWork Work, ILogger Logger);
