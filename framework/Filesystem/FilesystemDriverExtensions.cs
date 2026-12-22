using System.Diagnostics.CodeAnalysis;
using Larasharp.Framework.Filesystem.Contracts;
namespace Larasharp.Framework.Filesystem;

public static class FilesystemDriverExtensions
{
    public static IServiceCollection AddFilesystemDriver<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(
        this IServiceCollection services,
        string name)
        where T : class, IFilesystemDriver
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<IFilesystemDriver, T>(name);
    }
}
