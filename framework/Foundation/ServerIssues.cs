using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>Collects startup problems without including any configuration values that might be secret.</summary>
public sealed class ServerIssues
{
    private readonly List<string> messages = [];

    public IReadOnlyList<string> Messages => messages;

    public void Add(string setting, string reason, string fix) =>
        messages.Add($"- {setting}: {reason} Fix: {fix}");

    public void Check(string setting, object? instance, StoreReach? reach = null)
    {
        if (instance is ISingleServerOnly { IsSingleServerOnly: true } single)
            Add(setting, single.SingleServerReason, single.SingleServerFix);
        else if (reach is StoreReach.Process or StoreReach.Machine)
            Add(setting, $"{instance?.GetType().Name} keeps data on one server.", $"Set {setting} to a store that every server reaches.");
    }
}
