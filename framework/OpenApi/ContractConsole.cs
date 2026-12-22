using Larasharp.Framework.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.OpenApi;

/// <summary>Executes <c>contract:generate</c> and <c>contract:check</c> against a host's OpenAPI services.</summary>
public static class ContractConsole
{
    /// <summary>Gets the default checked-in snapshot path relative to the project root.</summary>
    public static string SnapshotPath => Contract.SnapshotPath;

    /// <summary>The <c>contract:generate</c> command name.</summary>
    public const string Generate = "contract:generate";

    /// <summary>The <c>contract:check</c> command name.</summary>
    public const string Check = "contract:check";

    /// <summary>Runs a contract CLI command and returns 0 on success or 1 on failure.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, string[] arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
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

    private static async Task<int> WriteAsync(JsonObject contract, string path, TextWriter output, MessageCatalog messages, CancellationToken cancellationToken)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(path, Contract.Serialize(contract), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(messages.Format("http.contract_written", ("Path", path)).AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> CheckAsync(
        JsonObject contract,
        Dictionary<string, string>? options,
        TextWriter output,
        TextWriter error,
        MessageCatalog messages,
        CancellationToken cancellationToken)
    {
        if (options is null)
            return await FailAsync(error, messages.Get("http.contract_usage"), cancellationToken).ConfigureAwait(false);
        var snapshot = options.GetValueOrDefault("--snapshot", Contract.SnapshotPath);
        var issues = new List<string>();
        CheckSnapshot(snapshot, contract, messages, issues);
        var findings = ContractBounds.Check(contract).ToList();
        if (options.TryGetValue("--released", out var released))
            CheckReleased(released, contract, findings, issues);
        issues.AddRange(findings.Select(issue => issue.Location + ": " + messages.Get(ContractIssueKinds.MessageKey(issue.Kind))));
        if (issues.Count > 0)
            return await FailAsync(error, string.Join(Environment.NewLine, issues), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(messages.Get("http.contract_passed").AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static void CheckSnapshot(string snapshot, JsonObject contract, MessageCatalog messages, List<string> issues)
    {
        if (!File.Exists(snapshot))
        {
            issues.Add(messages.Format("http.contract_stale", ("Path", snapshot)));
            return;
        }
        if (!TryRead(snapshot, out var parsed, out var readError))
        {
            issues.Add(readError!);
            return;
        }
        if (!JsonNode.DeepEquals(parsed, contract))
            issues.Add(messages.Format("http.contract_stale", ("Path", snapshot)));
    }

    private static void CheckReleased(string released, JsonObject contract, List<ContractIssue> findings, List<string> issues)
    {
        if (!TryRead(released, out var parsed, out var readError))
        {
            issues.Add(readError!);
            return;
        }
        findings.AddRange(ContractComparison.Compare(parsed!, contract));
    }

    private static bool TryRead(string path, out JsonObject? document, out string? error)
    {
        try
        {
            document = Contract.Read(path);
            error = null;
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            document = null;
            error = failure.Message;
            return false;
        }
    }

    private static Dictionary<string, string>? Options(ReadOnlySpan<string> arguments)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < arguments.Length; index++)
        {
            if (!TryReadOption(arguments, ref index, out var key, out var value) || !options.TryAdd(key, value))
                return null;
        }
        return options;
    }

    private static bool TryReadOption(ReadOnlySpan<string> arguments, ref int index, out string key, out string value)
    {
        var parts = arguments[index].Split('=', 2);
        key = parts[0];
        if (key is not ("--snapshot" or "--released"))
        {
            value = string.Empty;
            return false;
        }
        if (parts.Length == 2)
        {
            value = parts[1];
            return !string.IsNullOrWhiteSpace(value);
        }
        if (index + 1 >= arguments.Length)
        {
            value = string.Empty;
            return false;
        }
        value = arguments[++index];
        return !string.IsNullOrWhiteSpace(value);
    }

    private static async Task<int> FailAsync(TextWriter error, string message, CancellationToken cancellationToken)
    {
        await error.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        return 1;
    }
}
