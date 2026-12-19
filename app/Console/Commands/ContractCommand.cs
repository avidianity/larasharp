using Larasharp.App.Bootstrap;
using Larasharp.Framework.Http;
using Larasharp.Framework.OpenApi;

namespace Larasharp.App.Console.Commands;

/// <summary>
/// The contract commands for the command line.
/// <c>contract:generate [file]</c> writes the snapshot from the production routes.
/// <c>contract:check [--snapshot file] [--released file]</c> fails on a stale snapshot, an unbounded input,
/// or a breaking change from the released contract.
/// </summary>
internal static class ContractCommand
{
    public const string Generate = "contract:generate";
    public const string Check = "contract:check";

    /// <summary>Runs a contract command against the production host and returns the exit code.</summary>
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var app = Application.Create([]);
        await using (app.ConfigureAwait(false))
        {
            return await RunAsync(app.Services, [.. arguments], output, error, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<int> RunAsync(IServiceProvider services, string[] arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var messages = services.GetRequiredService<MessageCatalog>();
        var contract = await Contract.GenerateAsync(services, cancellationToken).ConfigureAwait(false);
        return arguments switch
        {
            [Generate] => await WriteAsync(contract, Contract.SnapshotPath, output, messages, cancellationToken).ConfigureAwait(false),
            [Generate, var path] => await WriteAsync(contract, path, output, messages, cancellationToken).ConfigureAwait(false),
            [Check, .. var options] => await CheckAsync(contract, Options(options), output, error, messages, cancellationToken).ConfigureAwait(false),
            _ => await FailAsync(error, messages.Get("http.contract_usage"), cancellationToken).ConfigureAwait(false),
        };
    }

    private static async Task<int> WriteAsync(System.Text.Json.Nodes.JsonObject contract, string path, TextWriter output, MessageCatalog messages, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, Contract.Serialize(contract), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(messages.Format("http.contract_written", ("Path", path)).AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> CheckAsync(
        System.Text.Json.Nodes.JsonObject contract,
        Dictionary<string, string>? options,
        TextWriter output,
        TextWriter error,
        MessageCatalog messages,
        CancellationToken cancellationToken)
    {
        if (options is null)
        {
            return await FailAsync(error, messages.Get("http.contract_usage"), cancellationToken).ConfigureAwait(false);
        }

        var snapshot = options.GetValueOrDefault("--snapshot", Contract.SnapshotPath);
        var issues = new List<string>();
        if (!File.Exists(snapshot) || !System.Text.Json.Nodes.JsonNode.DeepEquals(Contract.Read(snapshot), contract))
        {
            issues.Add(messages.Format("http.contract_stale", ("Path", snapshot)));
        }

        var findings = ContractBounds.Check(contract).ToList();
        if (options.TryGetValue("--released", out var released))
        {
            findings.AddRange(ContractComparison.Compare(Contract.Read(released), contract));
        }

        issues.AddRange(findings.Select(issue => issue.Location + ": " + messages.Get(ContractIssueKinds.MessageKey(issue.Kind))));
        if (issues.Count > 0)
        {
            return await FailAsync(error, string.Join(Environment.NewLine, issues), cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync(messages.Get("http.contract_passed").AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static Dictionary<string, string>? Options(ReadOnlySpan<string> arguments)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < arguments.Length; index += 2)
        {
            if (arguments[index] is not ("--snapshot" or "--released") || index + 1 >= arguments.Length)
            {
                return null;
            }

            options[arguments[index]] = arguments[index + 1];
        }

        return options;
    }

    private static async Task<int> FailAsync(TextWriter error, string message, CancellationToken cancellationToken)
    {
        await error.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        return 1;
    }
}
