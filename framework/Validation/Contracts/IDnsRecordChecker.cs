namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Verifies whether an email domain publishes valid DNS mail host records.</summary>
public interface IDnsRecordChecker
{
    /// <summary>Returns <see langword="true"/> when <paramref name="domain"/> resolves to a valid mail host.</summary>
    ValueTask<bool> HasValidMailHostAsync(string domain, CancellationToken cancellationToken = default);
}
