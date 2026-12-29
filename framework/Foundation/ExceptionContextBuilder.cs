using Larasharp.Framework.Foundation.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation;

/// <summary>Collects the context of one report, where a later source replaces the values of an earlier one.</summary>
internal sealed class ExceptionContextBuilder(Func<IReadOnlyDictionary<string, object?>>[] providers, ILogger logger)
{
    public Dictionary<string, object?> Build(
        Exception original,
        Exception mapped,
        IReadOnlyDictionary<string, object?>? extra)
    {
        var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var provider in providers)
            MergeContext(merged, InvokeContextProvider(provider));

        if (original is IHasExceptionContext originalContext)
            MergeContext(merged, InvokeExceptionContext(originalContext));

        if (!ReferenceEquals(original, mapped) && mapped is IHasExceptionContext mappedContext)
            MergeContext(merged, InvokeExceptionContext(mappedContext));

        MergeContext(merged, extra);
        return merged;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A faulty global context provider must not prevent exception reporting.")]
    private IReadOnlyDictionary<string, object?>? InvokeContextProvider(Func<IReadOnlyDictionary<string, object?>> provider)
    {
        try
        {
            return provider();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            ExceptionHandler.LogCallbackFailure(logger, failure);
            return null;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A faulty exception context implementation must not prevent exception reporting.")]
    private IReadOnlyDictionary<string, object?>? InvokeExceptionContext(IHasExceptionContext source)
    {
        try
        {
            return source.Context();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            ExceptionHandler.LogCallbackFailure(logger, failure);
            return null;
        }
    }

    private static void MergeContext(Dictionary<string, object?> target, IReadOnlyDictionary<string, object?>? source)
    {
        if (source is null)
            return;

        foreach (var (key, value) in source)
            target[key] = value;
    }
}
