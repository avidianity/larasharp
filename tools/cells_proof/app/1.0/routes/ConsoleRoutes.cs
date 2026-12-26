using System.Globalization;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Shop.App.Support;

namespace Shop.App.Routes;

internal static class ConsoleRoutes
{
    internal static void Register(Schedule schedule)
    {
        schedule.Call("daily", (services, _) => RecordAsync("daily", services!))
            .PerTenant().DailyAt(Environment.GetEnvironmentVariable("DAILY_AT") ?? "06:00");
        schedule.Call("minute", (services, _) => RecordAsync("minute", services!)).PerTenant().EveryMinute();
    }

    private static Task RecordAsync(string task, IServiceProvider services)
    {
        Journal.Write(task, services.GetRequiredService<ITenancy>().Required.Code, DateTimeOffset.UtcNow.ToString("HH:mm", CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }
}
