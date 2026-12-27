namespace Larasharp.Framework.Foundation;

/// <summary>Runs after every provider has registered its services, before the container is built.</summary>
public sealed record PostRegistration(Action<IServiceCollection> Action);
