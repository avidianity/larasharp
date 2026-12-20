using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.OpenApi;

public sealed class OpenApiServiceProvider(OpenApiSettings settings) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Version);
        services.AddSingleton(settings);
        services.AddSingleton<IPreflightCheck, OpenApiPreflightCheck>();
        services.AddContract(settings);
    }

    private sealed class OpenApiPreflightCheck : IPreflightCheck
    {
        public IEnumerable<string> RequiredKeys =>
        [
            .. ContractIssueKinds.All.Select(ContractIssueKinds.MessageKey),
            "http.contract_usage", "http.contract_written", "http.contract_stale", "http.contract_passed",
        ];
    }
}
