using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

/// <summary>Runs jobs with an isolation scope in an application that has no handler for scopes.</summary>
public sealed class JobIsolationTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(30);

    [Fact]
    public Task PayloadWithoutScopeHasNoIsolationField() => Harness.QueueAsync(Harness.Memory, (_, queue) =>
    {
        var payload = queue.Package(new RecordJob { Name = "plain" }, queue.Connection("main"), null);
        Assert.Null(payload.Isolation);
        Assert.DoesNotContain("isolation", PayloadJson.Write(payload), StringComparison.OrdinalIgnoreCase);
        return Task.CompletedTask;
    });

    [Fact]
    public Task PayloadStoresTheScopeOutsideTheLogContext() => Harness.QueueAsync(Harness.Memory, (harness, queue) =>
    {
        harness.Register(typeof(IIsolationScope), new FixedScope());
        var payload = queue.Package(new RecordJob { Name = "scoped" }, queue.Connection("main"), null);
        using var json = JsonDocument.Parse(PayloadJson.Write(payload));
        Assert.Equal("one", json.RootElement.GetProperty("isolation").GetString());
        Assert.Null(payload.Context);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ApplicationWithoutHandlerFailsScopedJobsWithoutTheirCode() => Harness.QueueAsync(Harness.Memory, async (harness, queue) =>
    {
        harness.Register(typeof(IIsolationScope), new FixedScope());
        await queue.DispatchAsync(new FlakyJob { Name = "scoped" }, Harness.Token).ConfigureAwait(true);

        Assert.Equal([JobOutcome.Failed], await Harness.StepsAsync(new Worker(queue, new WorkerOptions { Tries = 5 }), 1).ConfigureAwait(true));

        Assert.Empty(harness.Journal.Entries);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => queue.DispatchAsync(new FlakyJob { Name = "scoped" }, new DispatchOptions { Connection = "sync" }, Harness.Token)).ConfigureAwait(true);
        Assert.Equal("The job belongs to the isolation scope 'one', but this application has no IJobIsolation service.", error.Message);
        Assert.Empty(harness.Journal.Entries);
    });

    [Fact]
    public void AdmissionSaysWhyAndHowLongAJobWaits()
    {
        var reason = new InvalidOperationException("closed");

        Assert.Null(JobAdmission.Granted.Reason);
        Assert.Null(JobAdmission.Granted.Delay);
        Assert.True(JobAdmission.Granted.IsInScope);
        var postponed = JobAdmission.Postponed(reason, Delay, isInScope: true);
        Assert.Equal((reason, Delay, true), (postponed.Reason, postponed.Delay, postponed.IsInScope));
        var refused = JobAdmission.Refused(reason, isInScope: false);
        Assert.Equal((reason, null, false), (refused.Reason, refused.Delay, refused.IsInScope));
        Assert.Throws<ArgumentNullException>(() => JobAdmission.Refused(null!, isInScope: false));
        Assert.Throws<ArgumentNullException>(() => JobAdmission.Postponed(null!, Delay, isInScope: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => JobAdmission.Postponed(reason, TimeSpan.Zero, isInScope: false));
    }

    private sealed class FixedScope : IIsolationScope
    {
        public string Current => "one";

        public Func<Func<Task>, Task> Capture() => static work => work();
    }
}
