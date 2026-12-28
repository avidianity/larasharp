namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Explains a package failure without disclosing secrets. Returns null for an unrelated error.</summary>
public interface IFailureDescriber
{
    string? Describe(Exception exception);
}
