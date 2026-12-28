using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue;

/// <summary>The default queue connection.</summary>
public sealed record QueueOptions(string Connection) : ISettings<QueueOptions>
{
    internal const string Setting = "QUEUE_CONNECTION";

    public static string Section => "queue";

    public static QueueOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.String(Setting, ""));
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(Connection))
            throw SettingsError.Missing(Setting);
        services.CheckDriverDependencies<QueueOptions>(Connection);
        var names = services.GetServices<QueueConnection>().Select(static item => item.Name)
            .Concat(services.GetServices<IQueueBackend>().Select(backend => backend.FindConnection(services)?.Name).OfType<string>());
        CheckConnection(Connection, names);
    }

    internal static void CheckConnection(string connection, IEnumerable<string> names)
    {
        if (!names.Contains(connection, StringComparer.Ordinal))
            throw Unknown(connection, names);
    }

    internal static InvalidDataException Unknown(string connection, IEnumerable<string> names) =>
        SettingsError.UnregisteredDriver(Setting, connection,
            registered: [.. names.Where(DriverName.IsValid).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
}
