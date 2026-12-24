using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Contracts;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:clients", "List the OAuth clients.")]
internal sealed class OAuthClientsCommand(IOAuthClients clients) : ConsoleCommand
{
    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var rows = await clients.ListAsync(context.CancellationToken).ConfigureAwait(false);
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
