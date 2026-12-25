using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Filesystem;

/// <summary>Finds the owner of a file link, and checks its signature before anything of that owner is read.</summary>
/// <remarks>A link without a signature names its owner too, but a disk opens only public files for it.</remarks>
internal sealed class FileLinkScopes(ApplicationOptions options, Clock clock) : ILinkScopes
{
    public string? Find(HttpRequest request) =>
        FileLink.Read(request, options.FileOrigin) is { } link && (link.Address.Query.Length == 0 || IsSigned(link)) ? link.Scope : null;

    private bool IsSigned(FileLink link) =>
        new FileSignature(FileSignature.KeyOf(options.FileKey, link.Disk, link.Scope), clock.Now).IsValid(link.Address);
}
