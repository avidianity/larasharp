using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Contracts;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature(
    "oauth:client {name} {--redirect=*} {--scope=*} {--public} {--credentials} {--first-party}",
    "Create an OAuth client and show its secret once.")]
internal sealed class OAuthClientCommand(IOAuthClients clients) : ConsoleCommand
{
    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var arguments = context.Arguments;
        var draft = new NewOAuthClient(arguments.Get("name") ?? string.Empty)
        {
            IsConfidential = !arguments.Has("public"),
            RedirectUris = arguments.All("redirect"),
            GrantTypes = GrantTypes(arguments),
            Scopes = arguments.Has("scope") ? arguments.All("scope") : null,
            IsFirstParty = arguments.Has("first-party"),
        };
        CreatedOAuthClient created;
        try
        {
            created = await clients.CreateAsync(draft, context.CancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException error)
        {
            context.Output.Error(error.Message);
            return CommandExitCodes.Failure;
        }

        context.Output.Line($"Client ID: {created.Client.Id}");
        if (created.Secret is { } secret)
        {
            context.Output.Line($"Client secret: {secret.Reveal()}");
            context.Output.Warn("Store the secret now. It cannot be shown again.");
        }

        return CommandExitCodes.Success;
    }

    private static string[] GrantTypes(Arguments arguments)
    {
        string[] user = [OAuthGrantTypes.AuthorizationCode, OAuthGrantTypes.RefreshToken];
        if (!arguments.Has("credentials"))
            return user;
        return arguments.Has("redirect") ? OAuthGrantTypes.All : [OAuthGrantTypes.ClientCredentials];
    }
}
