namespace Larasharp.Framework.Console.Contracts;

/// <summary>Lets a service provider contribute package commands to the application console.</summary>
/// <remarks>Implement this on the provider of a package or on a provider of the application.</remarks>
public interface ICommandProvider
{
    /// <summary>Gets the commands, as <c>[typeof(InspectCommand)]</c>. Each is annotated with <see cref="CommandSignatureAttribute"/>.</summary>
    IReadOnlyList<CommandEntry> Commands { get; }
}
