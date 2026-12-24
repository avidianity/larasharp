using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Mcp;
using System.Security.Claims;

namespace Larasharp.Tests.McpHost;

/// <summary>Reports the caller before and after a pause, so concurrent calls would expose a shared user or scope.</summary>
[McpTool("who-am-i", "Names the caller.", ReadOnly = true)]
internal sealed class WhoAmITool(IAuthManager auth, IServiceProvider services) : McpStructuredTool<McpNoInput, CallerOutput>
{
    protected override async Task<McpStructuredResult<CallerOutput>> HandleAsync(
        McpNoInput input, McpRequest request, CancellationToken cancellationToken)
    {
        var before = services.GetRequiredService<CallMarker>().Id;
        await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken).ConfigureAwait(false);
        return new CallerOutput(
            request.User?.FindFirstValue(ClaimTypes.NameIdentifier),
            auth.User?.FindFirstValue(ClaimTypes.NameIdentifier),
            before,
            services.GetRequiredService<CallMarker>().Id);
    }
}
