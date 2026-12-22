namespace Larasharp.Framework.Configuration;

/// <summary>Authentication default guard settings.</summary>
public sealed record AuthOptions(string Default = "null")
{
    public string Guard => Default;
}
