using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Framework.Http.Bootstrap;

/// <summary>The startup gate owns startup failures. Later probes share the HTTP error reporting window.</summary>
internal sealed class LiveHealthCheck(IHealthCheck check, IServiceProvider services) : IHealthCheck
{
    internal static void Wrap(HealthCheckServiceOptions options)
    {
        foreach (var registration in options.Registrations)
        {
            var create = registration.Factory;
            registration.Factory = provider => new LiveHealthCheck(create(provider), provider);
        }
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (services.GetService<IHostApplicationLifetime>()?.ApplicationStarted.IsCancellationRequested != true)
            return await check.CheckHealthAsync(context, cancellationToken).ConfigureAwait(false);
        HealthCheckResult result;
        try
        {
            result = await check.CheckHealthAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            HealthProbe.ThrowIfCanceled();
            result = new HealthCheckResult(context.Registration.FailureStatus, exception: error);
        }
        if (result.Status == HealthStatus.Healthy)
            return result;
        HealthProbe.ThrowIfCanceled();
        var failure = result.Exception ?? new InvalidOperationException($"Health check {context.Registration.Name} returned {result.Status}.");
        var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
        using var report = http is null ? null : HttpErrorReportSink.BeginScope(http, HttpException.ServiceUnavailable(innerException: failure));
        await ExceptionReporting.ReportSafelyAsync(services, null, services.GetRequiredService<ILogger<LiveHealthCheck>>(),
            context.Registration.Name, failure, CancellationToken.None).ConfigureAwait(false);
        return result;
    }
}
