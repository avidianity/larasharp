using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>HTTP-typed convenience helpers for configuring <see cref="ExceptionConfiguration"/>.</summary>
public static class ExceptionConfigurationHttpExtensions
{
    /// <summary>Registers a custom HTTP renderer returning an <see cref="IResult"/>.</summary>
    public static ExceptionConfiguration Render<TException>(
        this ExceptionConfiguration configuration,
        Func<TException, HttpContext, IResult?> renderer) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(renderer);
        return configuration.Render<TException>((exception, context) =>
            context is HttpContext httpContext ? renderer(exception, httpContext) : null);
    }

    /// <summary>Registers a custom HTTP renderer returning an <see cref="ErrorBody"/>.</summary>
    public static ExceptionConfiguration Render<TException>(
        this ExceptionConfiguration configuration,
        Func<TException, HttpContext, ErrorBody?> renderer) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(renderer);
        return configuration.Render<TException>((exception, context) =>
            context is HttpContext httpContext ? renderer(exception, httpContext) : null);
    }

    /// <summary>Registers a custom HTTP renderer as an alias for <see cref="Render{TException}(ExceptionConfiguration, Func{TException, HttpContext, IResult?})"/>.</summary>
    public static ExceptionConfiguration Renderable<TException>(
        this ExceptionConfiguration configuration,
        Func<TException, HttpContext, IResult?> renderer) where TException : Exception =>
        configuration.Render(renderer);

    /// <summary>Configures a predicate deciding whether an HTTP error response should be rendered as JSON.</summary>
    public static ExceptionConfiguration ShouldRenderJsonWhen(
        this ExceptionConfiguration configuration,
        Func<HttpContext, Exception, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(predicate);
        return configuration.ShouldRenderJsonWhen((context, exception) =>
            context is HttpContext httpContext && predicate(httpContext, exception));
    }

    /// <summary>Registers a post-render HTTP response customizer operating on <see cref="IResult"/>.</summary>
    public static ExceptionConfiguration RespondUsing(
        this ExceptionConfiguration configuration,
        Func<IResult, Exception, HttpContext, IResult> customizer)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(customizer);
        return configuration.RespondUsing((response, exception, context) =>
            response is IResult result && context is HttpContext httpContext
                ? customizer(result, exception, httpContext)
                : response);
    }
}
