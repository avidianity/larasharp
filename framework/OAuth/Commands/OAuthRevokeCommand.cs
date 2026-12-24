using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Contracts;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:revoke {client}", "Revoke an OAuth client with all its tokens and consents.")]
internal sealed class OAuthRevokeCommand(IOAuthClients clients) : ConsoleCommand
{
    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!await clients.RevokeAsync(context.Arguments.Get("client") ?? string.Empty, context.CancellationToken).ConfigureAwait(false))
        {
            context.Output.Error("No client has this ID.");
            return CommandExitCodes.Failure;
        }

        context.Output.Info("Client revoked.");
        return CommandExitCodes.Success;
    }
}
