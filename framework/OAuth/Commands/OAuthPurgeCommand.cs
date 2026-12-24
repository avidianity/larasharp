using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:purge", "Delete expired OAuth requests, codes, tokens, and unused self-registered clients.")]
internal sealed class OAuthPurgeCommand(GrantStore grants) : ConsoleCommand
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(1);
    private static readonly TimeSpan UnusedClientAge = TimeSpan.FromDays(30);

    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await grants.PurgeAsync(Retention, UnusedClientAge, context.CancellationToken).ConfigureAwait(false);
        context.Output.Info("Expired OAuth rows deleted.");
        return CommandExitCodes.Success;
    }
}
