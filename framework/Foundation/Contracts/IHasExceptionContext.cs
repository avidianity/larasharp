namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Provides structured diagnostic context to include when reporting an exception.</summary>
public interface IHasExceptionContext
{
    /// <summary>Returns diagnostic key-value pairs associated with this exception.</summary>
    IReadOnlyDictionary<string, object?> Context();
}
