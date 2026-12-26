using System.Globalization;

namespace Larasharp.Framework.Console;

/// <summary>Turns the exit code of a command handler into an exception, for a command without an exit code of its own.</summary>
public static class CommandCheck
{
    /// <summary>Throws when the handler returns another exit code than 0.</summary>
    public static async Task SucceedsAsync(Task<int> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (await handler.ConfigureAwait(false) != CommandExitCodes.Success)
            throw new InvalidOperationException();
    }

    /// <summary>Throws with the error output of the handler when it returns another exit code than 0.</summary>
    public static async Task SucceedsAsync(Func<TextWriter, Task<int>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        if (await handler(error).ConfigureAwait(false) == CommandExitCodes.Success)
            return;
        var message = error.ToString().Trim();
        throw new InvalidOperationException(message.Length > 0 ? message : null);
    }
}
