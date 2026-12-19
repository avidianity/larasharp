using Larasharp.Framework.Scheduling;

namespace Larasharp.App.Routes;

internal static class ConsoleRoutes
{
    internal static void Register(Schedule schedule) => ArgumentNullException.ThrowIfNull(schedule);
}
