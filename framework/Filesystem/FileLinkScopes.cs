using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Filesystem;

/// <summary>Finds the owner of a file link, and checks its signature before anything of that owner is read.</summary>
/// <remarks>A link without a signature names its owner too, but a disk opens only public files for it.</remarks>
internal sealed class FileLinkScopes(ApplicationOptions options, Clock clock) : ILinkScopes
{
    public bool TryFind(HttpRequest request, out string? scope)
    {
        scope = null;
        if (FileLink.Read(request, options.FileOrigin) is not { } link)
            return false;
        if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && (link.Address.Query.Length == 0 || IsSigned(link)))
            scope = link.Scope;
        return true;
    }

    private bool IsSigned(FileLink link) =>
        new FileLinkSigner(FileLinkSigner.KeyOf(options.FileKey, link.Disk, link.Scope), clock.Now).IsValid(link.Address);
}
