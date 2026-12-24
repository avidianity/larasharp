namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Work that <see cref="DatabaseSeeder"/> does before it adds its row.</summary>
internal sealed class SeederAction(Func<Task> run)
{
    internal Task RunAsync() => run();
}
