using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Console;

/// <summary>Prevents concurrent runs of an isolated command.</summary>
public static class CommandIsolation
{
    internal const string OptionName = "isolated";

    internal static Parameter CreateOption() => new(
        OptionName,
        Shortcut: null,
        Flag: false,
        Multiple: false,
        Required: false,
        Default: null,
        Description: "Do not run the command if another instance of this command is already running",
        OptionalValue: true);

    /// <summary>Runs the command under its isolation lock when requested.</summary>
    public static async Task<int> ExecuteAsync(
        ICommand instance,
        string name,
        ConsoleContext context,
        IAtomicStore? fallbackAtomics,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (instance is not IIsolatableCommand isolatable || !context.Arguments.Has(OptionName))
            return await ConsoleCommand.RunAsync(instance, context).ConfigureAwait(false);
        var blockedExitCode = ResolveExitCode(isolatable, context.Arguments.Get(OptionName));
        var atomics = fallbackAtomics ?? context.Services?.GetService(typeof(IAtomicStore)) as IAtomicStore
            ?? throw new InvalidOperationException("An IAtomicStore service is required to run an --isolated command.");
        atomics.RequireReach($"The command '{name}' uses --isolated", StoreReach.Machine);
        var keySuffix = string.IsNullOrWhiteSpace(isolatable.IsolationLockKey) ? name : isolatable.IsolationLockKey;
        var isolationScope = context.Services?.GetService(typeof(IIsolationScope)) as IIsolationScope;
        var key = IsolationKey.Scope($"console:isolated:{keySuffix}", isolationScope?.Current);
        var owner = Guid.NewGuid().ToString("N");
        if (!await atomics.LockAsync(key, owner, isolatable.IsolationLockExpiresAfter, cancellationToken).ConfigureAwait(false))
            return blockedExitCode;
        try
        {
            return await ConsoleCommand.RunAsync(instance, context).ConfigureAwait(false);
        }
        finally
        {
            await atomics.UnlockAsync(key, owner, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static int ResolveExitCode(IIsolatableCommand command, string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return command.IsolationExitCode;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw new InvalidDataException($"Invalid --isolated exit code '{raw}'.");
    }
}
