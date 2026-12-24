using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Contracts;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:revoke {client}", "Revoke an OAuth client with all its tokens and consents.")]
internal sealed class OAuthRevokeCommand(IServiceProvider services) : OAuthStoreCommand<IOAuthClients>(services)
{
    protected override string Name => "oauth:revoke";

    protected override async Task<int> RunAsync(ConsoleContext context, IOAuthClients store)
    {
        if (!await store.RevokeAsync(context.Arguments.Get("client") ?? string.Empty, context.CancellationToken).ConfigureAwait(false))
        {
            context.Output.Error("No client has this ID.");
            return CommandExitCodes.Failure;
        }

        context.Output.Info("Client revoked.");
        return CommandExitCodes.Success;
    }
}
