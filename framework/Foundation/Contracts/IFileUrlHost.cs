namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Chooses the host of the file URLs that the framework makes inside an isolation scope.</summary>
internal interface IFileUrlHost
{
    /// <summary>Returns the origin with the host that serves the files of the current scope.</summary>
    /// <param name="origin">The configured origin of the disk.</param>
    /// <param name="signed">Whether the URL has a signature, which only the framework itself can check.</param>
    Uri Apply(Uri origin, bool signed);
}
