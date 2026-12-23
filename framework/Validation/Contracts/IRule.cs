namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Marker descriptor interface for structured validation rules created via <c>Rule.*</c>.</summary>
public interface IRule
{
    /// <summary>Canonical lowercase Laravel rule name (for example <c>required</c>, <c>email</c>, or <c>max</c>).</summary>
    string Name { get; }
}
