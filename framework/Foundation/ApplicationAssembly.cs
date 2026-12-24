using System.Reflection;

namespace Larasharp.Framework.Foundation;

/// <summary>Holds the assembly of the application, so that packages can discover its types.</summary>
public sealed record ApplicationAssembly(Assembly Value);
