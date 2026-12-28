namespace Larasharp.Framework.Foundation;

/// <summary>Checks that everything that needs the isolation scope of a request runs after the middleware that finds it.</summary>
/// <remarks>
/// A package that gives requests a scope registers one instance. The mark lives in the properties of the pipeline:
/// a branch of <c>Map</c> or <c>UseWhen</c> sees the mark of its parent, and never marks its parent.
/// </remarks>
/// <param name="opener">The call that adds the middleware of the package, such as <c>UseTenancy</c>.</param>
/// <param name="label">The word that the application uses for a scope, such as <c>tenant</c>.</param>
public sealed class ScopePipeline(string opener, string label)
{
    private const string Mark = "Larasharp.IsolationScope";

    /// <summary>The marks of ASP.NET Core for its own middleware, whose policies can read data of the scope.</summary>
    private static readonly (string Mark, string Name)[] HostMiddleware =
        [("__AuthenticationMiddlewareSet", "UseAuthentication"), ("__AuthorizationMiddlewareSet", "UseAuthorization")];

    private readonly List<string> early = [];
    private bool coversRoutes;
    private bool isVerified;

    /// <summary>Marks a pipeline whose next middleware runs inside the scope of the request.</summary>
    public void Open(IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (IsOpen(app))
            return;
        foreach (var (mark, name) in HostMiddleware)
        {
            if (app.Properties.ContainsKey(mark))
                Refuse(name);
        }

        app.Properties[Mark] = true;
    }

    /// <summary>Remembers middleware or an endpoint in a pipeline that has no scope yet.</summary>
    public void Require(IApplicationBuilder app, string name)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!IsOpen(app))
            Refuse(name);
    }

    /// <summary>Remembers whether the rate limits, idempotency keys and routes that follow run inside the scope.</summary>
    public void CloseMiddleware(IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        coversRoutes = IsOpen(app);
    }

    /// <summary>Stops the start of a server that would work outside of the scope of a request.</summary>
    public void Verify()
    {
        if (!coversRoutes)
            throw new InvalidOperationException(
                $"Requests need a {label}, but '{opener}' does not run for all of them. Call 'pipeline.{opener}();' first in 'WithMiddleware' of bootstrap/Application.cs, outside of 'Map' and 'UseWhen'.");
        if (early.Count > 0)
            throw Explain(string.Join("', '", early.Distinct(StringComparer.Ordinal)));
        isVerified = true;
    }

    private static bool IsOpen(IApplicationBuilder app) => app.Properties.ContainsKey(Mark);

    private void Refuse(string name)
    {
        if (isVerified)
            throw Explain(name);
        early.Add(name);
    }

    private InvalidOperationException Explain(string names) => new(
        $"'{names}' comes before '{opener}', so it would work without a {label}. "
        + $"Call 'pipeline.{opener}();' first in 'WithMiddleware' of bootstrap/Application.cs, and '{names}' after it. "
        + $"A branch of 'Map' or 'UseWhen' also has no {label} when it comes before '{opener}'.");
}
