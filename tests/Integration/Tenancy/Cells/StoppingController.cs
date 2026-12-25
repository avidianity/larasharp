using Larasharp.Framework.Tenancy.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Works until some time after the server began to stop, and then asks the gate.</summary>
internal sealed class StoppingController(TaskCompletionSource started, IServiceProvider services) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/stopping")]
    public async Task<string> Work()
    {
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(stopping.SetResult);
        started.SetResult();
        await stopping.Task.ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromMilliseconds(300), CancellationToken.None).ConfigureAwait(false);
        return services.GetRequiredService<ITenantGate>().Check(services.GetRequiredService<ITenancy>().Required).ToString();
    }
}
