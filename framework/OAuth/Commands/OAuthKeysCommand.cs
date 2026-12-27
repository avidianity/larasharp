using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:keys {--rotate} {--prepare} {--activate} {--show}", "Create or rotate the OAuth signing key.")]
internal sealed class OAuthKeysCommand(IHostEnvironment environment, ApplicationOptions application) : ConsoleCommand
{
    private static readonly string[] Steps = ["rotate", "prepare", "activate"];

    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        try
        {
            return await RunAsync(context).ConfigureAwait(false);
        }
        catch (InvalidOperationException error)
        {
            context.Output.Error(error.Message);
            return CommandExitCodes.Failure;
        }
    }

    private async Task<int> RunAsync(ConsoleContext context)
    {
        var steps = Steps.Where(context.Arguments.Has).ToArray();
        if (steps.Length > 1)
            throw new InvalidOperationException("Pass only one of --rotate, --prepare, and --activate.");
        var step = steps.FirstOrDefault();
        if (context.Arguments.Has("show"))
            return Show(context.Output, step ?? "rotate");
        var file = new SigningKeyFile(environment.ContentRootPath);
        if (!file.Exists)
            throw new InvalidOperationException("There is no .env file. Use --show and store the values in your secret manager.");
        if (step is null)
        {
            if (!await file.CreateAsync(context.CancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("OAUTH_PRIVATE_KEY is already set. Pass --rotate to replace it and keep its tokens valid.");
        }
        else
        {
            await file.ChangeAsync(keys => Apply(keys, step), context.CancellationToken).ConfigureAwait(false);
        }

        context.Output.Info(step == "prepare"
            ? "Next OAuth signing key written to .env. Give every server the same values, restart them all, and then pass --activate."
            : "OAuth signing key written to .env. Restart the application to use it.");
        return CommandExitCodes.Success;
    }

    /// <summary>Prints the changed values for a secret manager. This is the only place that prints a private key.</summary>
    private int Show(ConsoleOutput output, string step)
    {
        var options = application.Settings.Get<OAuthOptions>();
        var current = SigningKeyValues.From(options);
        foreach (var (name, value) in Apply(current, step).ChangesFrom(current))
            output.Line($"{name}={value}");
        return CommandExitCodes.Success;
    }

    private static SigningKeyValues Apply(SigningKeyValues keys, string step) => step switch
    {
        "prepare" => keys.Prepare(),
        "activate" => keys.Activate(),
        _ => keys.Active is null ? keys.Create() : keys.Prepare().Activate(),
    };
}
