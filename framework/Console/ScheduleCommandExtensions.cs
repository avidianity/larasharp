using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Scheduling;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Strongly-typed <see cref="ICommand"/> scheduling helpers for <see cref="Schedule"/>.</summary>
public static class ScheduleCommandExtensions
{
    /// <summary>Schedules an <see cref="ICommand"/> type annotated with <see cref="CommandSignatureAttribute"/>.</summary>
    public static ScheduledJob Command<TCommand>(this Schedule schedule, params string[] arguments)
        where TCommand : ICommand
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(arguments);
        var attribute = typeof(TCommand).GetCustomAttribute<CommandSignatureAttribute>()
            ?? throw new InvalidOperationException($"Command type {typeof(TCommand).FullName} is missing {nameof(CommandSignatureAttribute)}.");
        var name = attribute.Signature.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0];
        return schedule.Command(name, arguments);
    }
}
