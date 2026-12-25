namespace Larasharp.Framework.Foundation;

/// <summary>The console command that a host was started for. A web host has none.</summary>
/// <param name="Name">The name of the command, without its arguments.</param>
internal sealed record RunningCommand(string Name)
{
    internal static RunningCommand Of(string signature) => new(signature.Split(' ', 2)[0]);
}
