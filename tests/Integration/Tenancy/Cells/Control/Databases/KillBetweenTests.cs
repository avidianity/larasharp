using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>This test has logins and databases of its own, because it takes long and so runs beside the other ones.</summary>
public sealed class KillBetweenTests(CopyServers servers) : IClassFixture<CopyServers>
{
    /// <summary>One move between servers survives the deaths of all its steps.</summary>
    [DatabaseFact]
    public Task AKilledMoveGoesForward() => KilledMove.GoForwardAsync(servers, between: true, [.. Enumerable.Repeat(Range.All, 5)], stride: 3);
}
