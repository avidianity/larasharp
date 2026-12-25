namespace Larasharp.Framework.Foundation;

/// <summary>
/// Marks the partial class of the application that receives the generated method <c>All()</c>.
/// The method creates the providers of all installed packages, and a package comes after the packages that it uses.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class PackageListAttribute : Attribute;
