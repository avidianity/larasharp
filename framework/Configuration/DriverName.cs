namespace Larasharp.Framework.Configuration;

/// <summary>The rule for the name of a driver, such as <c>redis</c> or <c>single-file</c>.</summary>
public static class DriverName
{
    /// <summary>Tells whether the text has only ASCII letters, digits, <c>_</c> and <c>-</c>. Other texts can hold a secret, so no error may show them.</summary>
    public static bool IsValid(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length > 0 && name.All(static character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    }
}
