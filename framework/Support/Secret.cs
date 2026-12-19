namespace Larasharp.Framework.Support;

public sealed class Secret(string value)
{
    private readonly string value = value ?? throw new ArgumentNullException(nameof(value));

    public string Reveal() => value;

    public override string ToString() => "***";
}
