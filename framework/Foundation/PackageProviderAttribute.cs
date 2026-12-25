using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>Names a service provider of this package. Applications that install the package register it automatically.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class PackageProviderAttribute<TProvider> : Attribute
    where TProvider : IServiceProviderModule, new();
