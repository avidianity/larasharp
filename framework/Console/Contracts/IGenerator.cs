using Larasharp.Framework.Console.Stubs;

namespace Larasharp.Framework.Console.Contracts;

/// <summary>Renders a complete set of sources before the CLI writes any file.</summary>
public interface IGenerator
{
    string Signature { get; }

    IEnumerable<SourceFile> Render(Arguments arguments);
}
