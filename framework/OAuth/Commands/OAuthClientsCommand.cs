using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Contracts;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:clients", "List the OAuth clients.")]
internal sealed class OAuthClientsCommand(IServiceProvider services) : OAuthStoreCommand<IOAuthClients>(services)
{
    protected override string Name => "oauth:clients";

    protected override async Task<int> RunAsync(ConsoleContext context, IOAuthClients store)
    {
        var rows = await store.ListAsync(context.CancellationToken).ConfigureAwait(false);
        context.Output.Table(["ID", "Name", "Type", "Grants", "Status"], rows.Select(IReadOnlyList<string> (client) =>
        [
            client.Id,
            client.Name,
            client.IsConfidential ? "confidential" : "public",
            ScopeList.Format(client.GrantTypes),
            client.RevokedAt is null ? "active" : "revoked",
        ]));
        return CommandExitCodes.Success;
    }
}
