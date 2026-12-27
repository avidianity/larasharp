using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Declares the command signature, description, aliases, and visibility for command discovery.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CommandSignatureAttribute(string signature, string description) : Attribute
{
    /// <summary>Gets the name of the command, which is the first word of the signature.</summary>
    public string Name => SignatureTokenizer.Tokenize(Signature).Name;

    /// <summary>Gets the command signature.</summary>
    public string Signature { get; } = signature;

    /// <summary>Gets the command description.</summary>
    public string Description { get; } = description;

    /// <summary>Gets alternative names that invoke this command.</summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "C# attribute named properties require array types for collection arguments.")]
    public string[] Aliases { get; init; } = [];

    /// <summary>Gets a value indicating whether the command is hidden from the <c>list</c> output.</summary>
    public bool Hidden { get; init; }

    /// <summary>
    /// Gets a value indicating whether the providers boot before the command runs.
    /// Without that, the container is built, but a missing table or a check in <c>BootAsync</c> cannot stop the command.
    /// The command must then use no service that a provider prepares in <c>BootAsync</c>.
    /// </summary>
    public bool Boots { get; init; } = true;

    /// <summary>Gets a value indicating whether the command is refused when the settings are not safe for several servers. A command that does not boot is never refused.</summary>
    public bool ChecksServers { get; init; } = true;

    /// <summary>Gets a value indicating whether the command writes source files, and so is missing in a published application.</summary>
    public bool SourceOnly { get; init; }

    /// <summary>Reads the declaration of a command type.</summary>
    public static CommandSignatureAttribute Of(Type command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.GetCustomAttribute<CommandSignatureAttribute>()
            ?? throw new InvalidOperationException($"Command type {command.FullName} is missing {nameof(CommandSignatureAttribute)}.");
    }
}
