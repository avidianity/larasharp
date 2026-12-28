"""Exercise the database, login and job queue of an installed starter application."""

import secrets
import subprocess

from process import require, run
from services import application_postgres, postgres_settings, runs_linux_containers
from verify_guide import require_not_installed

FAILURE = """using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace DemoApp.App.Console.Commands;

[CommandSignature("probe:fail {kind}", "Exercise the command failure boundary.")]
internal sealed class FailureCommand : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        if (arguments.Get("kind") == "timeout")
            throw new TaskCanceledException("PRIVATE_TIMEOUT");
        throw new InvalidDataException("PRIVATE_SECRET");
    }
}
"""

CHECK = """using DemoApp.App.Bootstrap;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Queue;
using Xunit;

namespace DemoApp.Tests.Feature;

public sealed class DriverTests
{
    [Fact]
    public async Task LoginAndQueue()
    {
        var token = TestContext.Current.CancellationToken;
        var users = new InMemoryUserProvider();
        var setup = new ApplicationBuilderOptions { Services = services => services.AddSingleton<IAuthUserProvider>(users) };
        var root = ProjectRoot.Find(AppContext.BaseDirectory);
        await using var app = Application.Configure().CreateWeb([], setup, root);
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync(token);
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var password = Guid.NewGuid().ToString("N");
        users.Add(new AuthUser("tester", services.GetRequiredService<IHashManager>().Make(password)));
        var credentials = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = "tester", ["password"] = password };
        Assert.NotNull(await services.GetRequiredService<IAuthManager>().AttemptAsync(credentials, cancellationToken: token));

        var driver = services.GetRequiredService<QueueManager>().Connection("database").Driver;
        var job = new JobPayload { Id = Guid.NewGuid(), Job = "demo", Data = "{}" };
        await driver.PushAsync(job, TimeSpan.Zero, token);
        var claimed = await driver.PopAsync(["default"], TimeSpan.FromMinutes(1), token);
        Assert.NotNull(claimed);
        Assert.Equal(job.Id, claimed.Payload.Id);
        Assert.True(await driver.DeleteOwnedAsync(claimed, token));
        await app.StopAsync(token);
    }
}
"""


def verify_starters(installer, scratch):
    for database in ("sqlite", "postgres"):
        folder = scratch / database
        folder.mkdir()
        app = installer.create("DemoApp", folder, "--database", database, "--queue", "database")
        require_not_installed(app, "Larasharp.Database.Postgres" if database == "sqlite" else "Larasharp.Database.Sqlite")
        (app / "tests/Feature/DriverTests.cs").write_text(CHECK, encoding="utf-8")
        (app / "app/FailureCommand.cs").write_text(FAILURE, encoding="utf-8")
        run(["dotnet", "build", "--no-restore"], cwd=app, env=installer.env)
        if database == "sqlite":
            exercise(app, installer.env)
        elif runs_linux_containers():
            key = "STARTER_DATABASE_URL"
            with application_postgres(key):
                exercise(app, installer.env | postgres_settings(key))


def exercise(app, environment):
    env = environment | {"JWT_SECRET": secrets.token_hex(32)}
    for command in ("migrate", "about"):
        run(["dotnet", "run", "--no-build", "--project", "app", "--", command], cwd=app, env=env)
    run(["dotnet", "run", "--no-build", "--project", "tests", "--", "-class", "DemoApp.Tests.Feature.DriverTests"],
        cwd=app, env=env)

    for kind, secret in (("timeout", "PRIVATE_TIMEOUT"), ("invalid", "PRIVATE_SECRET")):
        result = subprocess.run(
            ["dotnet", "run", "--no-build", "--project", "app", "--", "probe:fail", kind],
            cwd=app, env=env | {"LOG_CHANNEL": "stack", "LOG_STACK": "daily,stderr"},
            capture_output=True, text=True, timeout=90, check=False,
        )
        require(result.returncode == 1 and "Runtime command failed." in result.stderr, f"Unexpected failure: {result}")
        require(secret not in result.stdout + result.stderr, "Private command error reached the console.")
        logs = (app / "storage/logs").glob("*.log")
        require(any(secret in line and "FailureCommand.HandleAsync" in line
                    for path in logs for line in path.read_text(encoding="utf-8").splitlines()),
                "Command exited before writing its exception and stack trace to the daily log.")
