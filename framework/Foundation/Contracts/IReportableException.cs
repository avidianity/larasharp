using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Allows an exception type to handle its own reporting.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Contract intentionally implemented by reportable exception types.")]
public interface IReportableException
{
    /// <summary>
    /// Reports the exception.
    /// Return <see langword="true"/> to stop further reporting and default logging,
    /// or <see langword="false"/> to continue through registered callbacks and default logging.
    /// </summary>
    Task<bool> ReportAsync(CancellationToken cancellationToken = default);
}
