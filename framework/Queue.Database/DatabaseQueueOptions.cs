using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Queue;

/// <summary>Dispatch and reservation defaults for the database queue.</summary>
public sealed record DatabaseQueueOptions(QueueDefaults Defaults) : ISettings<DatabaseQueueOptions>
{
    public static string Section => "queue.database";

    public static DatabaseQueueOptions Read(Env env) => new(QueueDefaults.Read(env, "DB"));

    public void Check(IServiceProvider services) => Defaults.Check("DB");
}
