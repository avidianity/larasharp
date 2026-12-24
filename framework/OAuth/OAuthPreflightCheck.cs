using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth;

/// <summary>Stops an HTTP server that has no usable signing key. Console commands still run, so they can create one.</summary>
internal sealed class OAuthPreflightCheck : IPreflightCheck
{
    public Task CheckAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services.GetRequiredService<SigningKeys>();
        return Task.CompletedTask;
    }
}
