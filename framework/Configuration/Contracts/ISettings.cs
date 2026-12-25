namespace Larasharp.Framework.Configuration.Contracts;

/// <summary>The settings of one package. The type reads, defaults and checks itself, so nothing needs reflection.</summary>
public interface ISettings<TSelf>
    where TSelf : class, ISettings<TSelf>
{
    /// <summary>The name of the section in <c>config:show</c>. Two packages cannot use the same name.</summary>
    static abstract string Section { get; }

    /// <summary>Reads the values from the environment, and fails with the name of a missing or wrong setting.</summary>
    static abstract TSelf Read(Env env);

    /// <summary>Checks the final values at startup, when all services are registered.</summary>
    void Check(IServiceProvider services)
    {
    }
}
