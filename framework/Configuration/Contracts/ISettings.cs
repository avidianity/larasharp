namespace Larasharp.Framework.Configuration.Contracts;

/// <summary>
/// The settings of one package. The type reads, defaults and checks itself, so nothing needs reflection. Reading only parses, because
/// the application can still supply a value in code, or not use the package at all.
/// </summary>
public interface ISettings<TSelf>
    where TSelf : class, ISettings<TSelf>
{
    /// <summary>The name of the section in <c>config:show</c>. Two packages cannot use the same name.</summary>
    static abstract string Section { get; }

    /// <summary>Reads the values from the environment. It fails for a text that it cannot parse, and never for a missing value.</summary>
    static abstract TSelf Read(Env env);

    /// <summary>
    /// Checks the final values at startup, when all services are registered. It demands what the selected driver needs, and checks ranges.
    /// </summary>
    void Check(IServiceProvider services)
    {
    }
}
