"""Application types discovered by the published starter, including a private command."""

SOURCE = """using FluentValidation;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;

namespace Larasharp.App.Console.Commands;

internal static class Probe
{
    [CommandSignature("probe:starter", "Run an application command.")]
    private sealed class StarterCommand(JobRegistry jobs, IGate gate, IServiceProvider services) : ICommand
    {
        public async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
        {
            var assembly = typeof(Probe).Assembly;
            if (!Discovery.Create<ISeeder>(assembly).Any(item => item.GetType().Name == "DatabaseSeeder"))
                throw new InvalidOperationException("Missing seeder");
            foreach (var name in new[] { "ProbeJob", "ProbeListener", "ProbeEvent", "ProbeNotice", "ProbeBroadcast" })
                _ = jobs.Resolve("Larasharp.App.Console.Commands." + name);
            _ = services.GetRequiredService<IValidator<ProbeEvent>>();
            _ = services.GetRequiredService<Marker>();
            if (Discovery.Create<IBroadcastChannel>(assembly).Count != 1)
                throw new InvalidOperationException("Missing channel");
            if (!await gate.AllowsAsync("read", new Resource(), cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Missing policy");
            await output.WriteLineAsync("Starter command ran".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    [UsePolicy(typeof(Policy))]
    private sealed class Resource;

    private sealed class Policy : IResourcePolicy<Resource>
    {
        public bool AllowsGuests => true;
        public ValueTask<AuthorizationResponse?> AuthorizeAsync(AccessActor actor, string ability, Resource? resource,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<AuthorizationResponse?>(AuthorizationResponse.Allow());
    }
}

internal sealed class Marker;

internal sealed class ProbeProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) => services.AddSingleton(new Marker());
}

internal sealed class ProbeChannel : IBroadcastChannel
{
    public Task<object?> JoinAsync(System.Security.Claims.ClaimsPrincipal user, IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken = default) => Task.FromResult<object?>(false);
}

internal sealed class ProbeJob : Job
{
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class ProbeEvent;
internal sealed class ProbeValidator : AbstractValidator<ProbeEvent>;

internal sealed class ProbeListener : IListener<ProbeEvent>
{
    public Task HandleAsync(ProbeEvent value, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class ProbeNotice : Notification
{
    public override IReadOnlyList<string> Via(Recipient recipient) => [];
}

internal sealed class ProbeBroadcast : IShouldBroadcast
{
    public IReadOnlyList<Channel> BroadcastOn() => [];
}
"""
