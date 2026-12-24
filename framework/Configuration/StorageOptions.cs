namespace Larasharp.Framework.Configuration;

public sealed record StorageOptions(string Disk)
{
    public bool Shared { get; init; }
}
