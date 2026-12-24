using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:keys {--rotate} {--show}", "Create or rotate the OAuth signing key.")]
internal sealed class OAuthKeysCommand(IHostEnvironment environment, ApplicationOptions application) : ConsoleCommand
{
    public override Task<int> ExecuteAsync(ConsoleContext context) => Task.FromResult(Run(context));

    private int Run(ConsoleContext context)
    {
        if (context.Arguments.Has("show"))
            return Show(context.Output);
        var file = new SigningKeyFile(environment.ContentRootPath);
        if (!file.Exists)
        {
            context.Output.Error("There is no .env file. Use --show and store the values in your secret manager.");
            return CommandExitCodes.Failure;
        }

        if (!file.Write(context.Arguments.Has("rotate")))
        {
            context.Output.Error("OAUTH_PRIVATE_KEY is already set. Pass --rotate to replace it and keep its tokens valid.");
            return CommandExitCodes.Failure;
        }

        context.Output.Info("OAuth signing key written to .env. Restart the application to use it.");
        return CommandExitCodes.Success;
    }

    /// <summary>Prints the values for a secret manager. This is the only place that prints a private key.</summary>
    private int Show(ConsoleOutput output)
    {
        output.Line($"{OAuthOptionsLoader.PrivateKeyName}={SigningKeys.Generate()}");
        if (application.Raw.GetValueOrDefault(OAuthOptionsLoader.PrivateKeyName) is { Length: > 0 } current)
        {
            var previous = SigningKeyFile.Retire(current, application.Raw.GetValueOrDefault(OAuthOptionsLoader.PreviousKeysName));
            output.Line($"{OAuthOptionsLoader.PreviousKeysName}={previous}");
        }

        return CommandExitCodes.Success;
    }
}
