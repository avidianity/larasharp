namespace Larasharp.Framework.OpenApi;

internal static class ContractEndpoint
{
    public static Task<string> PublishAsync(IServiceProvider services) => PublishedContract.PublishAsync(services);
}
