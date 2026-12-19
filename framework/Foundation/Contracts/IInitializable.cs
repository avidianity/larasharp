namespace Larasharp.Framework.Foundation.Contracts;

public interface IInitializable
{
    Task InitializeAsync(CancellationToken cancellationToken);
}
