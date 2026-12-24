using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Middleware;
using Microsoft.Extensions.Options;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Support.Http;

internal static class ReplayChecks
{
    internal static async Task CheckRetryAsync(WebApplication first, WebApplication second)
    {
        using var left = await first.StartClientAsync().ConfigureAwait(false);
        using var right = ReferenceEquals(first, second) ? left : await second.StartClientAsync().ConfigureAwait(false);
        const string Path = "/v1/test-unavailable";
        using var original = await left.SendJsonAsync(HttpMethod.Post, Path, "{}", "failed").ConfigureAwait(false);
        using var replay = await right.SendJsonAsync(HttpMethod.Post, Path, "{}", "failed").ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.Equal(TimeSpan.FromSeconds(120), replay.Headers.RetryAfter?.Delta);
        Assert.NotEqual(original.Headers.GetValues(RequestContext.RequestIdHeader).Single(),
            replay.Headers.GetValues(RequestContext.RequestIdHeader).Single());
    }

    internal static async Task CheckPendingAsync(WebApplication first, WebApplication second)
    {
        var settings = Options.Create(new HttpOptions { IdempotencyWait = TimeSpan.FromMilliseconds(100) });
        var waiter = new IdempotencyStore(second.Service<TimeProvider>(), settings, second.Services.GetService<IIdempotencyClaimStore>());
        var patient = new IdempotencyStore(second.Service<TimeProvider>(), Options.Create(new HttpOptions()), waiter.Store);
        var ownerStore = ReferenceEquals(first, second) ? patient : first.Service<IdempotencyStore>();

        var token = TestApi.Cancellation;
        var owner = Assert.IsType<IdempotencyOwner>(await ownerStore.ClaimAsync("pending", "body", token).ConfigureAwait(true));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var waiting = waiter.ClaimAsync("pending", "body", cancel.Token);
        await cancel.CancelAsync().ConfigureAwait(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting).ConfigureAwait(true);

        var failure = await Assert.ThrowsAsync<HttpException>(() => waiter.ClaimAsync("pending", "body", token)).ConfigureAwait(true);
        Assert.Equal(503, failure.Status);
        Assert.Equal("1", failure.Headers["Retry-After"]);
        await ownerStore.CompleteAsync(owner, new StoredResponse(201, null, null, ReadOnlyMemory<byte>.Empty)).ConfigureAwait(true);
        var late = Assert.IsType<IdempotencyReplay>(await patient.ClaimAsync("pending", "body", token).ConfigureAwait(true));
        Assert.Equal(201, late.Response.Status);
    }
}
