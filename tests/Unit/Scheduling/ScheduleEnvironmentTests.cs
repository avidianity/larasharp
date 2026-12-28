using Larasharp.Framework.Scheduling;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

[Collection(ProcessEnvironmentGroup.Name)]
public sealed class ScheduleEnvironmentTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData(" production ", false)]
    [InlineData("PRODUCTION", true)]
    [InlineData("staging", false)]
    public async Task WithoutAHostOnlyAnAbsentVariableDefaultsToProduction(string? value, bool expected)
    {
        var previous = Environment.GetEnvironmentVariable("APP_ENV");
        try
        {
            Environment.SetEnvironmentVariable("APP_ENV", value);
            var job = new Schedule().Call("check", _ => Task.CompletedTask).Environments("production");
            Assert.Equal(expected, await job.PassesFiltersAsync(null, TestContext.Current.CancellationToken));
        }
        finally
        {
            Environment.SetEnvironmentVariable("APP_ENV", previous);
        }
    }
}
