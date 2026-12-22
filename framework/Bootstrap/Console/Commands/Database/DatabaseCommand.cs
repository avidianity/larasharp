using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using System.Reflection;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal abstract class DatabaseCommand(string root, string signature) : RuntimeCommand(signature)
{
    private static readonly string[] BoolFlags = ["pretend", "force", "no-history-check", "seed"];
    private static readonly string[] ValueFlags = ["step", "class"];

    public sealed override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = Definition.LoadConfiguration(root);
        var migrationOptions = MigrationOptions.Default with
        {
            RequireHistoryTriggers = options.Database.RequireHistoryTriggers,
        };
        var result = await MigrationCommand.RunAsync(
            BuildArgs(arguments),
            DatabaseServiceProvider.ConnectionString(options),
            options.App.Environment,
            Path.Combine(root, "database"),
            migrationOptions,
            DiscoverSeeders(Definition.ApplicationAssembly),
            cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(result.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    internal string[] BuildArgs(Arguments arguments)
    {
        var args = new List<string> { Signature.Split(' ', 2)[0] };
        foreach (var flag in BoolFlags)
        {
            if (arguments.Has(flag))
                args.Add("--" + flag);
        }
        foreach (var flag in ValueFlags)
        {
            if (arguments.Get(flag) is { } value)
                args.Add($"--{flag}={value}");
        }
        return [.. args];
    }

    private static Dictionary<string, ISeeder> DiscoverSeeders(Assembly assembly) =>
        Discovery.Create<ISeeder>(assembly)
            .ToDictionary(seeder => seeder.GetType().Name, StringComparer.Ordinal);
}
