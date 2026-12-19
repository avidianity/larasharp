namespace Larasharp.Platform.Authorization;

public abstract class AccessActor
{
    private protected AccessActor(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }
}
