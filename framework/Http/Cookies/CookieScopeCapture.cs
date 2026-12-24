using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Http.Cookies;

internal sealed class CookieScopeCapture : IDisposable
{
    private List<(CookieMiddlewareFeature Feature, ICookieJar Jar)>? tracked;

    internal void Track(CookieMiddlewareFeature feature, ICookieJar jar)
    {
        tracked ??= [];
        foreach (var entry in tracked)
        {
            if (ReferenceEquals(entry.Feature, feature) && ReferenceEquals(entry.Jar, jar))
                return;
        }

        tracked.Add((feature, jar));
    }

    public void Dispose()
    {
        if (tracked is null)
            return;

        var entries = tracked;
        tracked = null;
        foreach (var (feature, jar) in entries)
            feature.CaptureAndDetachJar(jar);
    }
}
