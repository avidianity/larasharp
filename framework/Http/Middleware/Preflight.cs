using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.OpenApi;
using FluentValidation;
using Microsoft.AspNetCore.Mvc.Controllers;
using Larasharp.Framework.Http.Controllers;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>
/// Checks the application before the server listens: every message key exists, every route has a known limiter
/// and validators for its inputs, and every dependency check passes. Any failure stops startup.
/// </summary>
internal sealed class Preflight(
    MessageCatalog messages,
    IServiceScopeFactory scopes,
    HealthCheckService checks,
    IOptions<HttpOptions> options) : IHostedLifecycleService
{
    internal IEndpointRouteBuilder? Routes { get; set; }

    /// <summary>Every <c>lang/en</c> key the framework itself uses.</summary>
    public static IEnumerable<string> RequiredKeys =>
    [
        .. ErrorCodes.All.Select(ErrorCodes.MessageKey),
        .. ContractIssueKinds.All.Select(ContractIssueKinds.MessageKey),
        ErrorRenderer.SummaryOneKey, ErrorRenderer.SummaryManyKey,
        ErrorTranslation.InvalidTypeKey, ErrorTranslation.UnknownFieldKey, ErrorTranslation.InvalidJsonKey,
        "http-validation.NotNullValidator",
        PageQuery.PerPageKey, PageQuery.CursorKey, IdempotencyMiddleware.RequiredKey, IdempotencyMiddleware.TooLongKey,
        "http.contract_usage", "http.contract_written", "http.contract_stale", "http.contract_passed",
    ];

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        messages.Require(RequiredKeys);
        ValidateRateLimits(options.Value);

        var routes = Routes ?? throw new InvalidOperationException("The HTTP kernel has not configured routing.");
        foreach (var endpoint in routes.DataSources.SelectMany(source => source.Endpoints))
        {
            var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (action is null || !action.ControllerTypeInfo.IsAssignableTo(typeof(Controller))
                || action.AttributeRouteInfo is null || endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Count is not > 0)
                throw new InvalidOperationException($"Route {endpoint.DisplayName} requires a controller action with an explicit HTTP method and route.");
            ThrottleMiddleware.Check(endpoint, options.Value);
        }

        var scope = scopes.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var validators = scope.ServiceProvider.GetServices<IValidator>();
        foreach (var component in validators.SelectMany(validator => validator.CreateDescriptor().Rules).SelectMany(rule => rule.Components))
        {
            component.GetUnformattedErrorMessage();
        }

        var (healthy, report) = await ReadinessCheck.CheckAsync(checks, options.Value, cancellationToken).ConfigureAwait(false);
        if (!healthy)
        {
            var failed = report.Checks.Where(check => check.Value != "ok").Select(check => check.Key);
            throw new InvalidOperationException("Startup checks failed: " + string.Join(", ", failed) + ".");
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static void ValidateRateLimits(HttpOptions http)
    {
        if (!http.RateLimits.ContainsKey(HttpOptions.DefaultLimiter))
        {
            throw new InvalidOperationException($"The default rate limiter '{HttpOptions.DefaultLimiter}' is not configured.");
        }

        foreach (var (name, limit) in http.RateLimits)
        {
            if (limit <= 0)
            {
                throw new InvalidOperationException($"The rate limiter '{name}' must allow at least one request per minute.");
            }
        }
    }
}
