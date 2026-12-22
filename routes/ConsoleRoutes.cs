using Larasharp.Framework.Scheduling;

namespace Larasharp.App.Routes;

internal static class ConsoleRoutes
{
    // Add `using Larasharp.Framework.Console;` to schedule typed commands with `schedule.Command<TCommand>()`.
    internal static void Register(Schedule schedule) => ArgumentNullException.ThrowIfNull(schedule);
}
