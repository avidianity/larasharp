using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:purge", "Delete expired OAuth requests, codes, tokens, and unused self-registered clients.")]
internal sealed class OAuthPurgeCommand(IServiceProvider services) : OAuthStoreCommand<GrantStore>(services)
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(1);
    private static readonly TimeSpan UnusedClientAge = TimeSpan.FromDays(30);

    protected override string Name => "oauth:purge";

    protected override async Task<int> RunAsync(ConsoleContext context, GrantStore store)
    {
        await store.PurgeAsync(Retention, UnusedClientAge, context.CancellationToken).ConfigureAwait(false);
        context.Output.Info("Expired OAuth rows deleted.");
        return CommandExitCodes.Success;
    }
}
