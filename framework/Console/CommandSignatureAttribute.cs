namespace Larasharp.Framework.Console;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CommandSignatureAttribute(string signature, string description) : Attribute
{
    public string Signature { get; } = signature;
    public string Description { get; } = description;
}
