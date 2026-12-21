using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Queue;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class ScheduleLaravel13ParityTests
{
    private static CancellationToken Token => Harness.Token;

    [Theory]
    [InlineData("@yearly", "0 0 1 1 *")]
    [InlineData("@annually", "0 0 1 1 *")]
    [InlineData("@monthly", "0 0 1 * *")]
    [InlineData("@weekly", "0 0 * * 0")]
    [InlineData("@daily", "0 0 * * *")]
    [InlineData("@midnight", "0 0 * * *")]
    [InlineData("@hourly", "0 * * * *")]
    [InlineData("0\t9\t*\tJAN-DEC/3\tMON-FRI", "0 9 * JAN-DEC/3 MON-FRI")]
    public void CronSupportsMacrosTabsAndNamedMonthsWeekdays(string input, string expectedText)
    {
        var parsed = CronExpression.Parse(input);
        Assert.Equal(expectedText, parsed.Text);
    }

    [Fact]
    public void CronNamedMonthsWeekdaysAndHourSkipEvaluateAccurately()
    {
        var expr = CronExpression.Parse("15 14 * JAN,JUL MON-FRI");
        var mondayJan = new DateTimeOffset(2026, 1, 5, 14, 15, 0, TimeSpan.Zero);
        var sundayJan = new DateTimeOffset(2026, 1, 4, 14, 15, 0, TimeSpan.Zero);
        Assert.True(expr.IsDue(mondayJan));
        Assert.False(expr.IsDue(sundayJan));
        Assert.Equal(mondayJan, expr.Next(new DateTimeOffset(2026, 1, 5, 10, 5, 0, TimeSpan.Zero)));

        var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var nyExpr = CronExpression.Parse("45 14 * * MON");
        // Monday 2026-01-05 14:45 EST = 19:45 UTC; starting from 10:10 EST (15:10 UTC) exercises non-UTC hour advance.
        var expected = new DateTimeOffset(2026, 1, 5, 19, 45, 0, TimeSpan.Zero);
        Assert.Equal(expected, nyExpr.Next(new DateTimeOffset(2026, 1, 5, 15, 10, 0, TimeSpan.Zero), ny));
    }

    [Fact]
    public void FrequenciesComposeWithoutOverwritingIndependentFields()
    {
        var schedule = new Schedule();
        Assert.Equal("0 * * * 1-5", schedule.Job<ControlJob>().Weekdays().Hourly().Expression.Text);
        Assert.Equal("0 * * * 1-5", schedule.Job<ControlJob>().Hourly().Weekdays().Expression.Text);
        Assert.Equal("45 13 * * 1", schedule.Job<ControlJob>().Mondays().At("13:45").Expression.Text);
        Assert.Equal("0 9 * * 0,6", schedule.Job<ControlJob>().Daily().At("09:00").Weekends().Expression.Text);

        var sub = schedule.Job<ControlJob>().Weekdays().EveryTenSeconds();
        Assert.Equal("* * * * 1-5", sub.Expression.Text);
        Assert.Equal(10, sub.RepeatSeconds);
        sub.EveryMinute();
        Assert.Null(sub.RepeatSeconds);
    }

    [Fact]
    public void AllLaravel13FrequencyAndDayHelpersProduceExpectedExpressions()
    {
        var s = new Schedule();
        Assert.Equal(1, s.Job<ControlJob>().EverySecond().RepeatSeconds);
        Assert.Equal(2, s.Job<ControlJob>().EveryTwoSeconds().RepeatSeconds);
        Assert.Equal(5, s.Job<ControlJob>().EveryFiveSeconds().RepeatSeconds);
        Assert.Equal(10, s.Job<ControlJob>().EveryTenSeconds().RepeatSeconds);
        Assert.Equal(15, s.Job<ControlJob>().EveryFifteenSeconds().RepeatSeconds);
        Assert.Equal(20, s.Job<ControlJob>().EveryTwentySeconds().RepeatSeconds);
        Assert.Equal(30, s.Job<ControlJob>().EveryThirtySeconds().RepeatSeconds);

        Assert.Equal("*/2 * * * *", s.Job<ControlJob>().EveryTwoMinutes().Expression.Text);
        Assert.Equal("*/3 * * * *", s.Job<ControlJob>().EveryThreeMinutes().Expression.Text);
        Assert.Equal("*/4 * * * *", s.Job<ControlJob>().EveryFourMinutes().Expression.Text);
        Assert.Equal("*/10 * * * *", s.Job<ControlJob>().EveryTenMinutes().Expression.Text);
        Assert.Equal("0,30 * * * *", s.Job<ControlJob>().EveryThirtyMinutes().Expression.Text);

        Assert.Equal("5,25,45 * * * *", s.Job<ControlJob>().HourlyAt(5, 25, 45).Expression.Text);
        Assert.Equal("15 1-23/2 * * *", s.Job<ControlJob>().EveryOddHour(15).Expression.Text);
        Assert.Equal("0 */2 * * *", s.Job<ControlJob>().EveryTwoHours().Expression.Text);
        Assert.Equal("10 */3 * * *", s.Job<ControlJob>().EveryThreeHours(10).Expression.Text);
        Assert.Equal("0 */4 * * *", s.Job<ControlJob>().EveryFourHours().Expression.Text);
        Assert.Equal("30 */6 * * *", s.Job<ControlJob>().EverySixHours(30).Expression.Text);

        Assert.Equal("0 1,13 * * *", s.Job<ControlJob>().TwiceDaily().Expression.Text);
        Assert.Equal("15 2,14 * * *", s.Job<ControlJob>().TwiceDailyAt(2, 14, 15).Expression.Text);
        Assert.Equal("30 8 * * 3", s.Job<ControlJob>().WeeklyOn(DayOfWeek.Wednesday, "8:30").Expression.Text);
        Assert.Equal("0 15 4 * *", s.Job<ControlJob>().MonthlyOn(4, "15:00").Expression.Text);
        Assert.Equal("0 12 1,16 * *", s.Job<ControlJob>().TwiceMonthly(1, 16, "12:00").Expression.Text);
        Assert.Equal("0 0 1 1-12/3 *", s.Job<ControlJob>().Quarterly().Expression.Text);
        Assert.Equal("0 14 4 1-12/3 *", s.Job<ControlJob>().QuarterlyOn(4, "14:00").Expression.Text);
        Assert.Equal("0 0 1 1 *", s.Job<ControlJob>().Yearly().Expression.Text);
        Assert.Equal("15 17 6 6 *", s.Job<ControlJob>().YearlyOn(6, 6, "17:15").Expression.Text);

        Assert.Equal("* * * * 0", s.Job<ControlJob>().Sundays().Expression.Text);
        Assert.Equal("* * * * 1", s.Job<ControlJob>().Mondays().Expression.Text);
        Assert.Equal("* * * * 2", s.Job<ControlJob>().Tuesdays().Expression.Text);
        Assert.Equal("* * * * 3", s.Job<ControlJob>().Wednesdays().Expression.Text);
        Assert.Equal("* * * * 4", s.Job<ControlJob>().Thursdays().Expression.Text);
        Assert.Equal("* * * * 5", s.Job<ControlJob>().Fridays().Expression.Text);
        Assert.Equal("* * * * 6", s.Job<ControlJob>().Saturdays().Expression.Text);
        Assert.Equal("* * * * 1,3,5", s.Job<ControlJob>().Days(DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Monday).Expression.Text);
    }

    [Fact]
    public void FrequencyValidationRejectsInvalidInputs()
    {
        var job = new Schedule().Job<ControlJob>();
        Assert.Throws<ArgumentOutOfRangeException>(() => job.EverySeconds(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.EverySeconds(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.EverySeconds(31));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.HourlyAt(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.HourlyAt(60));
        Assert.Throws<ArgumentException>(() => job.HourlyAt([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.HourlyAt(10, 61));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.TwiceDailyAt(24, 12));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.MonthlyOn(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.YearlyOn(13, 1));
        Assert.Throws<ArgumentException>(() => job.Days());
        Assert.Throws<ArgumentException>(() => job.Environments("  "));
        Assert.Throws<ArgumentException>(() => job.Description(" "));
    }

    [Fact]
    public void LastDayOfMonthHandlesLeapYearsAndMonthLengths()
    {
        var job = new Schedule().Job<ControlJob>().LastDayOfMonth("23:30");
        Assert.Equal(new DateTimeOffset(2024, 2, 29, 23, 30, 0, TimeSpan.Zero), job.NextDue(new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2025, 2, 28, 23, 30, 0, TimeSpan.Zero), job.NextDue(new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2026, 4, 30, 23, 30, 0, TimeSpan.Zero), job.NextDue(new DateTimeOffset(2026, 4, 15, 0, 0, 0, TimeSpan.Zero)));
        Assert.False(job.IsDueAt(new DateTimeOffset(2026, 4, 29, 23, 30, 0, TimeSpan.Zero)));
        Assert.True(job.IsDueAt(new DateTimeOffset(2026, 4, 30, 23, 30, 0, TimeSpan.Zero)));
    }

    [Fact]
    public Task BetweenUnlessBetweenAndEnvironmentsFilterExecution() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var services = new ServiceCollection()
            .AddSingleton<IHostEnvironment>(new FakeHostEnvironment("Staging"))
            .BuildServiceProvider();
        await using (services.ConfigureAwait(true))
        {
            var queue = new QueueManager(new QueueSetup
            {
                Connections = [new QueueConnection("main", new FakeQueueDriver())],
                Default = "main",
                Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
                Time = harness.Time,
                Atomics = harness.CreateAtomics(),
                Failed = new NullFailedJobStore(),
                Services = services,
            });
            var hits = new List<string>();
            var schedule = new Schedule();
            schedule.Call("daytime", _ => { hits.Add("daytime"); return Task.CompletedTask; })
                .EveryMinute().Timezone("America/New_York").Between("09:00", "17:00");
            schedule.Call("overnight", _ => { hits.Add("overnight"); return Task.CompletedTask; })
                .EveryMinute().Between("22:00", "04:00");
            schedule.Call("quiet", _ => { hits.Add("quiet"); return Task.CompletedTask; })
                .EveryMinute().UnlessBetween("01:00", "03:00");
            schedule.Call("staging-only", _ => { hits.Add("staging-only"); return Task.CompletedTask; })
                .EveryMinute().Environments("staging", "production");
            schedule.Call("prod-only", _ => { hits.Add("prod-only"); return Task.CompletedTask; })
                .EveryMinute().Environments("production");

            // 2026-01-15 02:00 UTC == 21:00 EST (outside 09:00-17:00 NY, inside 22:00-04:00 UTC, inside quiet 01:00-03:00 UTC).
            harness.Time.Freeze(new DateTimeOffset(2026, 1, 15, 2, 0, 0, TimeSpan.Zero));
            var scheduler = new Scheduler(schedule, queue);
            await scheduler.RunAsync(Token).ConfigureAwait(true);
            Assert.Equal(["overnight", "staging-only"], hits);

            // 2026-01-15 15:00 UTC == 10:00 EST (inside 09:00-17:00 NY, outside 22:00-04:00 UTC, outside 01:00-03:00 UTC).
            hits.Clear();
            harness.Time.Freeze(new DateTimeOffset(2026, 1, 15, 15, 0, 0, TimeSpan.Zero));
            await scheduler.RunAsync(Token).ConfigureAwait(true);
            Assert.Equal(["daytime", "quiet", "staging-only"], hits);
        }
    });

    [Fact]
    public Task JobFactoryQueueRoutingAndTypedCommandOverloadsWork() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var fake = new QueueFake(JobDiscovery.Discover(typeof(Harness).Assembly));
        var sequence = 0;
        var schedule = new Schedule();
        schedule.Job(() => new RecordJob { Name = $"gen-{++sequence}" }).EveryMinute();
        schedule.Job<ControlJob>("priority").EveryMinute();
        schedule.Job<ControlJob>(new DispatchOptions { Queue = "custom" }).EveryMinute();
        schedule.Job<RecordJob>(() => null!).Named("null-factory").EveryMinute();

        var scheduler = new Scheduler(schedule, harness.Manager(fake));
        var first = await scheduler.RunAsync(Token).ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await scheduler.RunAsync(Token).ConfigureAwait(true);

        Assert.Equal(["gen-1", "gen-2"], fake.Pushed<RecordJob>().Select(job => job.Name).ToArray());
        fake.AssertPushedOn<ControlJob>("priority");
        fake.AssertPushedOn<ControlJob>("custom");
        Assert.Equal(2, fake.Payloads.Count(payload => payload.Queue == "priority"));
        Assert.Equal(2, fake.Payloads.Count(payload => payload.Queue == "custom"));
        Assert.Equal("dispatch failed", first[3].Reason);

        var typed = new Schedule();
        var cmd = typed.Command<TypedSampleCommand>("--flag=1");
        Assert.Equal("app:typed-sample --flag=1", cmd.Name);
        Assert.NotNull(new TypedSampleCommand());
        Assert.Throws<InvalidOperationException>(() => typed.Command<UnattributedCommand>());
    });

    [CommandSignature("app:typed-sample {--flag=0}", "Sample typed command.")]
    private sealed class TypedSampleCommand : ICommand
    {
        public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private abstract class UnattributedCommand : ICommand
    {
        public abstract Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken);
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
