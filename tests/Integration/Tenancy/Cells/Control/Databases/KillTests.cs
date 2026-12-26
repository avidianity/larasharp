using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>These tests have logins and databases of their own, because they take long and so run beside the other ones.</summary>
public sealed class KillTests(CopyServers servers) : IClassFixture<CopyServers>
{
    /// <summary>About half of the commands of the copy.</summary>
    private const int Half = 88;

    /// <summary>
    /// The commands before which each step dies in one chain: of the fence, the copy, the check, the migrations and the end.
    /// Together the chains let every step die before every command.
    /// </summary>
    private static readonly Range[][] Chains =
    [
        [Range.All, Range.EndAt(Half), None, Range.All, Range.All],
        [None, Range.StartAt(Half), None, None, None],
        [None, None, Range.All, None, None],
    ];

    private static Range None => 0..0;

    /// <summary>Each step dies before its first command, then before its second one, and so on, and always goes on from what is left.</summary>
    [DatabaseFact]
    public async Task AKilledMoveGoesForward()
    {
        var ends = await Task.WhenAll(Chains.Select(chain => KilledMove.GoForwardAsync(servers, between: false, chain, stride: 1))).ConfigureAwait(false);
        // A step that no chain follows to its end has commands that nobody tried.
        Assert.All(Enumerable.Range(0, Chains[0].Length), step => Assert.Contains(ends, end => end[step]));
    }
}
