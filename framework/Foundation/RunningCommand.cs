namespace Larasharp.Framework.Foundation;

/// <summary>The console command that a host was started for. A web host has none.</summary>
/// <param name="Name">The name of the command, without its arguments.</param>
public sealed record RunningCommand(string Name)
{
    /// <summary>Extracts a command name from its signature.</summary>
    internal static RunningCommand Of(string signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        return new(signature.Split(' ', 2)[0]);
    }
}
