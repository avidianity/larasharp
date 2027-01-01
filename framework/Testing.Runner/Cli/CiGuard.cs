namespace Larasharp.Framework.Testing.Runner.Cli;

internal static class CiGuard
{
    private static readonly string[] CiVariables =
    [
        "CI",
        "GITHUB_ACTIONS",
        "TF_BUILD",
        "GITLAB_CI",
        "BUILDKITE",
        "CIRCLECI",
        "JENKINS_URL",
    ];

    internal static (bool IsAllowed, string? ErrorMessage) Validate(
        bool affected,
        bool allowCi,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        if (!affected || allowCi)
            return (true, null);

        var lookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        foreach (var name in CiVariables)
        {
            var value = lookup(name);
            if (IsTruthyCiValue(value))
            {
                return (
                    false,
                    $"Refusing to run '--affected' in CI (detected environment variable '{name}'). Pass '--tia-allow-ci' to explicitly opt in.");
            }
        }

        return (true, null);
    }

    private static bool IsTruthyCiValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        return !trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)
            && !trimmed.Equals("0", StringComparison.Ordinal);
    }
}
