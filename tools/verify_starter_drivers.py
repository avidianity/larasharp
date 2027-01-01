"""Exercise the database, login and job queue of an installed starter application."""

import os
import secrets
import subprocess

from process import require, run
from services import application_postgres, planned_services, postgres_settings, runs_linux_containers, services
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
using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;
using Larasharp.Framework.Queue.Workers;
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

        var cache = services.GetRequiredService<CacheManager>().Store();
        await cache.PutAsync("starter", "ready", TimeSpan.FromMinutes(1), token);
        Assert.Equal("ready", await cache.GetAsync("starter", token));
        var queue = services.GetRequiredService<QueueManager>();
        var marker = Path.Combine(root, "handled");
        Assert.True(await queue.DispatchAsync(new DemoApp.App.ProbeJob { Marker = marker }, token));
        if (queue.Connection(null).Name != "sync")
            Assert.Equal(JobOutcome.Succeeded, await new Worker(queue, new WorkerOptions()).RunNextAsync(token));
        Assert.Equal("done", await File.ReadAllTextAsync(marker, token));
        await app.StopAsync(token);
    }
}
"""


JOB = """using Larasharp.Framework.Queue;

namespace DemoApp.App;

internal sealed class ProbeJob : Job
{
    public required string Marker { get; init; }

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) =>
        File.WriteAllTextAsync(Marker, "done", cancellationToken);
}
"""


def verify_redis_queue(installer, scratch):
    app = installer.create("RedisShop", scratch, "--database", "sqlite", "--queue", "redis")
    run(["dotnet", "build", "--no-restore"], cwd=app, env=installer.env)
    command = ["dotnet", "run", "--project", "app", "--no-build", "--"]
    with services(planned_services(["redis"])):
        env = installer.env | {"REDIS_CONNECTION": os.environ["DRIVER_REDIS"]}
        run([*command, "migrate"], cwd=app, env=env)
        failed = subprocess.check_output([*command, "queue:failed"], cwd=app, env=env, text=True, timeout=60)
        require("No failed jobs found." in failed, f"Redis queue lost its database store: {failed}")


def verify_starters(installer, scratch):
    if runs_linux_containers() or os.environ.get("DRIVER_REDIS"):
        verify_redis_queue(installer, scratch)
    for database in ("sqlite", "postgres", "none"):
        folder = scratch / database
        folder.mkdir()
        choices = [] if database == "none" else ["--cache", "database", "--queue", "database"]
        app = installer.create("DemoApp", folder, "--database", database, *choices)
        (app / "app/ProbeJob.cs").write_text(JOB, encoding="utf-8")
        require_not_installed(app, "Larasharp.Database.Postgres" if database == "sqlite" else "Larasharp.Database.Sqlite")
        (app / "tests/Feature/DriverTests.cs").write_text(CHECK, encoding="utf-8")
        install_failure_probes(app)
        run(["dotnet", "build", "--no-restore"], cwd=app, env=installer.env)
        if database != "postgres":
            exercise(app, installer.env, migrate=database != "none")
        elif runs_linux_containers():
            key = "STARTER_DATABASE_URL"
            with application_postgres(key):
                exercise(app, installer.env | postgres_settings(key))


def exercise(app, environment, migrate=True):
    env = environment | {"JWT_SECRET": secrets.token_hex(32)}
    for command in (["migrate"] if migrate else []) + ["about", "config:show"]:
        run(["dotnet", "run", "--no-build", "--project", "app", "--", command], cwd=app, env=env)
    run(["dotnet", "run", "--no-build", "--project", "tests", "--", "--filter-class", "DemoApp.Tests.Feature.DriverTests"],
        cwd=app, env=env)

    verify_failures(app, env)


def install_failure_probes(app):
    (app / "app/FailureCommand.cs").write_text(FAILURE, encoding="utf-8")
    for file, marker, phase in (
        ("bootstrap/Application.cs", "AppConfig.Configure(config);", "config"),
        ("app/Providers/AppServiceProvider.cs", "public void Register(IServiceCollection services)\n    {", "register"),
        ("app/Providers/AppServiceProvider.cs", "cancellationToken.ThrowIfCancellationRequested();", "boot"),
    ):
        path = app / file
        source = path.read_text(encoding="utf-8")
        require(marker in source, f"Missing {phase} probe location")
        probe = f"""
        if (Environment.GetEnvironmentVariable("PROBE_FAILURE") == "{phase}")
            throw new InvalidDataException("PRIVATE_OUTER", new IOException("PRIVATE_INNER"));"""
        path.write_text(source.replace(marker, marker + probe), encoding="utf-8")


def verify_failures(app, env):
    def fail(command, channel, phase=""):
        result = subprocess.run(
            ["dotnet", "run", "--no-build", "--project", "app", "--", *command.split()],
            cwd=app, env=env | {"LOG_CHANNEL": channel, "PROBE_FAILURE": phase},
            capture_output=True, text=True, timeout=60, check=False,
        )
        require(result.returncode == 1 and result.stderr.count("Runtime command failed.") == 1,
                f"Unexpected failure for {command} ({phase}): {result}")
        require("PRIVATE_" not in result.stdout, f"Private command error reached stdout: {command}")
        return result.stderr

    for phase, location in (("config", "Application.cs:line"), ("register", "AppServiceProvider.cs:line")):
        for command in ("queue:work --once", "serve"):
            error = fail(command, "stderr", phase)
            require(all(part in error for part in ("System.IO.InvalidDataException", "System.IO.IOException", location))
                    and "PRIVATE_" not in error, f"Unsafe or incomplete startup error: {error}")

    for command, phase, secret, frame in (
        ("probe:fail timeout", "", "PRIVATE_TIMEOUT", "FailureCommand.HandleAsync"),
        ("probe:fail invalid", "", "PRIVATE_SECRET", "FailureCommand.HandleAsync"),
        ("serve", "boot", "PRIVATE_OUTER", "AppServiceProvider.BootAsync"),
        ("schedule:run", "boot", "PRIVATE_OUTER", "AppServiceProvider.BootAsync"),
        ("queue:work --once", "boot", "PRIVATE_OUTER", "AppServiceProvider.BootAsync"),
    ):
        error = fail(command, "stderr", phase)
        require(error.count(secret) == 1 and frame in error and "exception.reported" in error,
                f"Expected one logged exception for {command}: {error}")
        def logged_errors():
            logs = (app / "storage/logs").glob("*.log")
            return sum(secret in line and frame in line
                       for path in logs for line in path.read_text(encoding="utf-8").splitlines())

        before = logged_errors()
        error = fail(command, "daily", phase)
        require("PRIVATE_" not in error and frame not in error, f"Private command error reached stderr: {command}")
        require(logged_errors() == before + 1, "Expected one exception and stack trace in the daily log before exit.")
