using Larasharp.Framework.Console.Contracts;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>A command that a provider offers. Its constructors stay in a trimmed or native application.</summary>
public sealed record CommandEntry
{
    private CommandEntry([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type) => Type = type;

    /// <summary>Gets the type. The container creates it when the command runs.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
    public Type Type { get; }

    /// <summary>Gets the declaration of the command.</summary>
    public CommandSignatureAttribute Signature => CommandSignatureAttribute.Of(Type);

    /// <summary>Lets a provider list its commands as <c>[typeof(InspectCommand)]</c>.</summary>
    public static implicit operator CommandEntry([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type) => FromType(type);

    /// <summary>Names a command by its type.</summary>
    /// <exception cref="ArgumentException">The type is no command that can be created.</exception>
    public static CommandEntry FromType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return IsCommand(type) ? new(type) : throw new ArgumentException($"{type.FullName} is no command: it must be a concrete class that implements ICommand.", nameof(type));
    }

    /// <summary>Finds the commands of an application. They stay in a trimmed application only when its own assembly starts the program.</summary>
    internal static IEnumerable<CommandEntry> In(Assembly application) =>
        application.GetTypes()
            .Where(static type => IsCommand(type) && type.IsDefined(typeof(CommandSignatureAttribute), inherit: false))
            .Select(static type => new CommandEntry(type));

    private static bool IsCommand(Type type) =>
        type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters && type.IsAssignableTo(typeof(ICommand));
}
