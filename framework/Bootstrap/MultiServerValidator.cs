using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Runs the single-server checks contributed by installed packages.</summary>
internal static class MultiServerValidator
{
    public static void Validate(IServiceProvider services, SettingsStore options)
    {
        if (!options.Get<AppOptions>().MultiServer)
            return;

        var issues = new ServerIssues();
        foreach (var check in services.GetServices<ServerCheck>().Distinct())
            check(services, issues);

        var count = issues.Messages.Count;
        if (count == 0)
            return;

        var noun = count == 1 ? "issue" : "issues";
        throw SettingsError.Of("APP_MULTI_SERVER=true",
            $"refused {count} single-server configuration {noun}:{Environment.NewLine}{string.Join(Environment.NewLine, issues.Messages)}");
    }
}
