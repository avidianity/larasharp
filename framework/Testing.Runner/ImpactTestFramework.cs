using System.Reflection;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner;

/// <summary>xUnit v3 test framework integrating Larasharp Test Impact Analysis and time-balanced sharding.</summary>
public sealed class ImpactTestFramework : XunitTestFramework
{
    private readonly string? _configFileName;

    /// <summary>Initializes a new instance of <see cref="ImpactTestFramework"/>.</summary>
    public ImpactTestFramework()
        : this(configFileName: null)
    {
    }

    /// <summary>Initializes a new instance of <see cref="ImpactTestFramework"/> with an optional configuration file path.</summary>
    public ImpactTestFramework(string? configFileName)
        : base(configFileName)
    {
        _configFileName = configFileName;
    }

    /// <inheritdoc />
    protected override ITestFrameworkExecutor CreateExecutor(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var testAssembly = new XunitTestAssembly(
            assembly,
            _configFileName,
            assemblyName: null,
            assemblyPath: null,
            targetFramework: null,
            uniqueID: null,
            version: null);
        return new ImpactTestFrameworkExecutor(testAssembly);
    }
}
