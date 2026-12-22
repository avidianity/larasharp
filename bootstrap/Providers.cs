using Larasharp.App.Providers;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.App.Bootstrap;

internal static class Providers
{
    internal static IServiceProviderModule[] All() =>
    [
        new AppServiceProvider(),
    ];
}
