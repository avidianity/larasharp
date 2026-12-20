using Larasharp.Framework.Filesystem.Contracts;
namespace Larasharp.Framework.Filesystem;

public static class FilesystemDriverExtensions
{
    public static IServiceCollection AddFilesystemDriver<T>(this IServiceCollection services, string name)
        where T : class, IFilesystemDriver
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<IFilesystemDriver, T>(name);
    }
}
