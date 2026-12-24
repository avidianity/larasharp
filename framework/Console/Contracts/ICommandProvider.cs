namespace Larasharp.Framework.Console.Contracts;

/// <summary>Lets a service provider contribute package commands to the application console.</summary>
/// <remarks>Implement this on a provider listed in the application providers.</remarks>
public interface ICommandProvider
{
    /// <summary>Gets the command types annotated with <see cref="CommandSignatureAttribute"/>.</summary>
    IReadOnlyList<Type> Commands { get; }
}
