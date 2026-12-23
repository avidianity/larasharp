using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Equality comparer implementing Laravel <c>distinct</c> with <c>strict</c> and <c>ignore_case</c> modes.</summary>
internal sealed class DistinctComparer(bool strict, bool ignoreCase) : IEqualityComparer, IEqualityComparer<object?>
{
    public new bool Equals(object? x, object? y) =>
        StructuralValueComparer.AreEqual(x, y, strict, ignoreCase);

    public int GetHashCode(object obj) =>
        StructuralValueComparer.ComputeHashCode(obj, strict, ignoreCase);
}
