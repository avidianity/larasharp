namespace Larasharp.Framework.Configuration.Contracts;

/// <summary>Settings whose final defaults depend on services registered by other packages.</summary>
public interface ISettingsResolver<TSelf> : ISettings<TSelf> where TSelf : class, ISettings<TSelf>
{
    /// <summary>Builds the injectable settings after the host verifies and freezes the store.</summary>
    TSelf Resolve(IServiceProvider services);
}
