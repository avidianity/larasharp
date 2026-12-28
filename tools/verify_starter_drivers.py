"""Exercise the database, login and job queue of an installed starter application."""

import secrets

from process import run
from services import application_postgres, postgres_settings, runs_linux_containers
from verify_guide import require_not_installed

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
