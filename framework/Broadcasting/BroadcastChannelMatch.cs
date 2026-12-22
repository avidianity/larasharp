using System.Security.Claims;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Result of matching an incoming channel name against a registered pattern.</summary>
public sealed record BroadcastChannelMatch(
    string Pattern,
    IReadOnlyDictionary<string, string> Parameters,
    Func<IServiceProvider, ClaimsPrincipal, IReadOnlyDictionary<string, string>, CancellationToken, Task<object?>> InvokeAsync);
