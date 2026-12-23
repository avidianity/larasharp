namespace Larasharp.Framework.Validation;

/// <summary>Segment-based concrete path preserving keys that contain literal dots and container types.</summary>
internal sealed class ConcretePath : IEquatable<ConcretePath>
{
    private readonly int hashCode;

    public ConcretePath(IReadOnlyList<Segment> segments)
    {
        Segments = segments;
        DisplayPath = string.Join('.', segments.Select(static s => s.Key));
        var hash = new HashCode();
        foreach (var segment in segments)
        {
            hash.Add(segment.Key, StringComparer.Ordinal);
        }

        hashCode = hash.ToHashCode();
    }

    public IReadOnlyList<Segment> Segments { get; }

    public string DisplayPath { get; }

    public bool HasAncestorIn(HashSet<ConcretePath> paths)
    {
        if (paths.Count == 0 || Segments.Count <= 1)
        {
            return false;
        }

        for (var length = 1; length < Segments.Count; length++)
        {
            if (paths.Contains(Slice(length)))
            {
                return true;
            }
        }

        return false;
    }

    public void AddProperAncestorsTo(HashSet<ConcretePath> target)
    {
        for (var length = 1; length < Segments.Count; length++)
        {
            target.Add(Slice(length));
        }
    }

    public ConcretePath Append(Segment segment)
    {
        var next = new Segment[Segments.Count + 1];
        for (var i = 0; i < Segments.Count; i++)
        {
            next[i] = Segments[i];
        }

        next[Segments.Count] = segment;
        return new ConcretePath(next);
    }

    public bool Equals(ConcretePath? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || hashCode != other.hashCode || Segments.Count != other.Segments.Count) return false;
        for (var i = 0; i < Segments.Count; i++)
        {
            if (!string.Equals(Segments[i].Key, other.Segments[i].Key, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is ConcretePath other && Equals(other);

    public override int GetHashCode() => hashCode;

    private ConcretePath Slice(int length)
    {
        var prefix = new Segment[length];
        for (var i = 0; i < length; i++)
        {
            prefix[i] = Segments[i];
        }

        return new ConcretePath(prefix);
    }

    internal readonly record struct Segment(string Key, bool InList, int ListIndex = -1);
}
