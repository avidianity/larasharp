using Larasharp.Framework.Scheduling;

namespace Larasharp.App.Routes;

internal static class ConsoleRoutes
{
    internal static void Register(Schedule schedule)
    {
        // Add `using Larasharp.Framework.Console;` to schedule typed commands with `schedule.Command<TCommand>()`.
    }
}
