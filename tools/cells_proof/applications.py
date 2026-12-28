"""Make the programs of the proof from the packed packages, as a developer does it with the guides."""

from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import re
import shutil

from verify_guide import NO_POSTGRES, next_stamp

SOURCES = Path(__file__).resolve().parent / "app"
MIGRATIONS = "database/tenant/migrations/pgsql"
GUIDES = Path(__file__).resolve().parents[2] / "docs"
APPLICATION = "Shop"
PLACE = "        // Register custom middleware with `pipeline.UseMiddleware<T>()`.\n"
PIPELINE = """        pipeline.UseWebSockets();
        pipeline.UseTenancy();
        pipeline.UseLarasharpAuthentication();
        pipeline.UseBroadcastingSocketId();
"""
USINGS = """using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Tenancy;
"""
BUILD_LIMIT = 300


class Applications:
    """The published programs: three versions of the application, the router and the control tool."""

    def __init__(self, programs, installer, folder):
        self._programs = programs
        self._installer = installer
        self._folder = folder
        self._published = folder / "published"

    def program(self, name):
        """Return the folder of a published program."""
        return self._published / name

    def command(self, name, *arguments):
        entry = {"router": "Router.dll", "control": "Control.dll"}.get(name, f"{APPLICATION}.Host.dll")
        return ["dotnet", str(self.program(name) / entry), *arguments]

    def build(self):
        self._folder.mkdir()
        old = self._create_application()
        new = shutil.copytree(old, self._folder / "newer" / APPLICATION)
        add_sources("1.1", new)
        lanes = [
            lambda: [self._publish(old / "app", f"shop-{version}", version) for version in ("1.0.0", "1.0.1")],
            lambda: self._publish(new / "app", "shop-1.1.0", "1.1.0"),
            lambda: self._create_tool("web", "Router", "Larasharp.Tenancy.Cells.Router", "cells-router.md"),
            lambda: self._create_tool("console", "Control", "Larasharp.Tenancy.Cells.Control", "cells-control.md"),
        ]
        with ThreadPoolExecutor(len(lanes)) as pool:
            for lane in [pool.submit(lane) for lane in lanes]:
                lane.result()

    def _run(self, *command, folder, env=None):
        return self._programs.run(" ".join(command[:3]), ["dotnet", *command], self._installer.env | (env or {}), folder, BUILD_LIMIT)

    def _create_application(self):
        application = self._installer.create(APPLICATION, self._folder, "--cache", "redis", "--queue", "database")
        for package in ("Larasharp.Broadcasting.Redis", "Larasharp.Tenancy", "Larasharp.Tenancy.Cells"):
            self._run("add", "app", "package", package, "--version", self._installer.version, folder=application)
        for command in ("tenant:install", "cell:install"):
            self._run("run", "--project", "app", "--", command, folder=application, env=NO_POSTGRES)
        add_sources("1.0", application)
        startup = application / "bootstrap/Application.cs"
        text = startup.read_text(encoding="utf-8")
        startup.write_text(USINGS + text.replace(PLACE, PIPELINE), encoding="utf-8")
        return application

    def _publish(self, project, name, version):
        self._run("publish", "-c", "Release", f"-p:Version={version}", "-o", str(self.program(name)), folder=project)

    def _create_tool(self, template, name, package, guide):
        self._run("new", template, "--name", name, folder=self._folder)
        project = self._folder / name
        # The feed is known only to the application, and the installer has written it there.
        shutil.copy(self._folder / APPLICATION / "NuGet.Config", project)
        self._run("add", "package", package, "--version", self._installer.version, folder=project)
        sample = re.search(r"^```csharp\n(.*?)^```$", (GUIDES / guide).read_text(encoding="utf-8"), re.MULTILINE | re.DOTALL)
        (project / "Program.cs").write_text(sample[1], encoding="utf-8")
        self._publish(project, name.lower(), "1.0.0")


def add_sources(version, application):
    """Copy the code of a version. Its migrations get the current time, because the ones of the packages have it too."""
    shutil.copytree(SOURCES / version, application, ignore=shutil.ignore_patterns("*.sql"), dirs_exist_ok=True)
    folder = application / MIGRATIONS
    for source in sorted((SOURCES / version / MIGRATIONS).glob("*.sql")):
        shutil.copy(source, folder / f"{next_stamp(folder)}_{source.name}")


def environment(settings):
    """Return the environment of a deployed program: only what the system needs, and its own settings."""
    kept = ("PATH", "HOME", "DOTNET_ROOT", "TMPDIR", "LANG", "DOCKER_HOST", "DOCKER_CONFIG", "DOCKER_CONTEXT")
    return {name: os.environ[name] for name in kept if name in os.environ} | {"DOTNET_CLI_TELEMETRY_OPTOUT": "1"} | settings
