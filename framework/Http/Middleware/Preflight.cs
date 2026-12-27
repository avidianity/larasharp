using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Controllers;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>
/// Checks the application before the server listens: every message key exists, every route has a known limiter
/// and registered startup checks pass, and every dependency check passes. Any failure stops startup.
/// </summary>
internal sealed class Preflight(
    MessageCatalog messages,
    IServiceScopeFactory scopes,
    HealthCheckService checks,
    IOptions<HttpOptions> options,
    IEnumerable<IPreflightCheck> preflightChecks) : IHostedLifecycleService
{
    internal IEndpointRouteBuilder? Routes { get; set; }

    /// <summary>Every HTTP <c>lang/en</c> key the framework itself uses.</summary>
    public static IEnumerable<string> RequiredKeys =>
    [
        .. ErrorCodes.All.Select(ErrorCodes.MessageKey),
        ErrorRenderer.SummaryOneKey, ErrorRenderer.SummaryManyKey,
        ErrorTranslation.InvalidTypeKey, ErrorTranslation.UnknownFieldKey, ErrorTranslation.InvalidJsonKey, ErrorTranslation.InvalidToonKey,
        IdempotencyMiddleware.RequiredKey, IdempotencyMiddleware.TooLongKey, IdempotencyMiddleware.InvalidKey,
    ];

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        messages.Require(RequiredKeys.Concat(preflightChecks.SelectMany(check => check.RequiredKeys)));
        ValidateOptions(options.Value);

        var routes = Routes ?? throw new InvalidOperationException("The HTTP kernel has not configured routing.");
        foreach (var endpoint in routes.DataSources.SelectMany(source => source.Endpoints))
        {
            if (endpoint.Metadata.GetMetadata<IFrameworkEndpointMetadata>() is null)
            {
                var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
                if (action is null || !action.ControllerTypeInfo.IsAssignableTo(typeof(Controller))
                    || action.AttributeRouteInfo is null || endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Count is not > 0)
                    throw new InvalidOperationException($"Route {endpoint.DisplayName} requires a controller action with an explicit HTTP method and route.");
            }
            ThrottleMiddleware.Check(endpoint, options.Value);
        }

        var scope = scopes.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        foreach (var check in preflightChecks)
            await check.CheckAsync(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);

        var report = await checks.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
        // A stop during the checks is no failure of a service.
        cancellationToken.ThrowIfCancellationRequested();
        if (report.Status != HealthStatus.Healthy)
            throw Failure(report);
    }

    private static InvalidOperationException Failure(HealthReport report)
    {
        var failed = report.Entries.Where(check => check.Value.Status != HealthStatus.Healthy).OrderBy(check => check.Key, StringComparer.Ordinal).ToArray();
        Exception[] causes = [.. failed.Select(check => check.Value.Exception).OfType<Exception>()];
        var failure = new InvalidOperationException(
            "Startup checks failed:" + string.Concat(failed.Select(check => $"\n- {check.Key}: {Reason(check.Value)}")),
            causes.Length > 1 ? new AggregateException(causes) : causes.FirstOrDefault());
        failure.Data["larasharp.config.safe"] = true;
        return failure;
    }

    /// <summary>
    /// The health check service copies the message of an exception that a check did not catch. That message can contain an address or a login, so
    /// only the type of the exception is safe to show.
    /// </summary>
    private static string Reason(HealthReportEntry check) => check switch
    {
        { Exception: OperationCanceledException } => "No answer in time. Check that the service runs, and check its address and its login in the settings.",
        { Exception: { } error } when string.IsNullOrWhiteSpace(check.Description) || check.Description == error.Message => $"{error.GetType().Name}. The log has the details.",
        { Description: { Length: > 0 } description } => description,
        _ => "The check gave no reason.",
    };

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static void ValidateOptions(HttpOptions http)
    {
        Require(http.MaxRequestBodyBytes > 0, "HttpOptions.MaxRequestBodyBytes must be greater than zero.");
        Require(http.MaxNegotiationBufferBytes > 0, "HttpOptions.MaxNegotiationBufferBytes must be greater than zero.");
        Require(http.MaxIdempotencyEntries > 0, "HttpOptions.MaxIdempotencyEntries must be greater than zero.");
        Require(http.MaxIdempotencyBodyBytes > 0, "HttpOptions.MaxIdempotencyBodyBytes must be greater than zero.");
        Require(http.IdempotencyLifetime > TimeSpan.Zero, "HttpOptions.IdempotencyLifetime must be greater than zero.");
        Require(http.IdempotencyWait > TimeSpan.Zero, "HttpOptions.IdempotencyWait must be greater than zero.");
        Require(http.ShutdownTimeout > TimeSpan.Zero, "HttpOptions.ShutdownTimeout must be greater than zero.");
        Require(http.ErrorReportWindow >= TimeSpan.Zero, "HttpOptions.ErrorReportWindow must not be negative.");
        Require(!string.IsNullOrWhiteSpace(http.VersionHeader), "HttpOptions.VersionHeader must not be empty.");
        Require(http.Caller is not null, "HttpOptions.Caller must not be null.");
        ValidateRateLimits(http);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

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
