using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

public sealed class Access(AccessActor actor, IGrants grants, IServiceProvider services)
{
    private static readonly object Denial = new();
    private readonly AccessActor actor = actor ?? throw new ArgumentNullException(nameof(actor));
    private readonly IGrants grants = grants ?? throw new ArgumentNullException(nameof(grants));
    private readonly IServiceProvider services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>Checks whether an authorization policy refused access.</summary>
    public static bool IsDenial(UnauthorizedAccessException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Data.Contains(Denial);
    }

    internal static void MarkDenial(UnauthorizedAccessException exception) => exception.Data[Denial] = true;

    public IGate Gate => new Gate(actor, services, grants);

    public async ValueTask DemandAsync<T>(string permission, T resource, CancellationToken cancellationToken = default)
        where T : notnull
    {
        await Gate.AuthorizeAsync(permission, resource, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<bool> AllowsAsync<T>(string permission, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        Gate.AllowsAsync(permission, resource, cancellationToken);

    public ValueTask<AuthorizationResponse> InspectAsync<T>(string permission, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        Gate.InspectAsync(permission, resource, cancellationToken);
}
