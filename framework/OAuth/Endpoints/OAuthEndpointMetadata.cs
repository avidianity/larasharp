using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.OAuth.Endpoints;

internal sealed class OAuthEndpointMetadata : IFrameworkEndpointMetadata
{
    public string Subsystem => "OAuth";
}
