namespace Larasharp.Framework.Context;

internal sealed class ContextState
{
    public ContextState()
        : this(new ContextBucket(), new ContextBucket())
    {
    }

    private ContextState(ContextBucket data, ContextBucket hidden)
    {
        Data = data;
        Hidden = hidden;
    }

    public ContextBucket Data { get; }

    public ContextBucket Hidden { get; }

    public bool IsCompletelyEmpty => Data.IsEmpty && Hidden.IsEmpty;

    public ContextState Clone() => new(Data.Clone(), Hidden.Clone());

    public void Flush()
    {
        Data.Clear();
        Hidden.Clear();
    }
}
