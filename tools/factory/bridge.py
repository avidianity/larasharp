"""Run the original tests across the one-time project and namespace migration."""
import re
import shutil

from proof import require

SOURCE = ("app", "framework", "config", "routes")
IMPORTS = """Authorization Bootstrap Cache Config Configuration Console Console.Commands Database Events
Filesystem Http Http.Exceptions Http.Middleware Http.Pagination Http.Pagination.Generic Http.Routing Logging
Notifications OpenApi Queue Queue.Batches Queue.Drivers Queue.Failures Queue.Locks Queue.Middleware
Queue.Workers Scheduling Support Telemetry Testing Validation Validation.Generic"""


def adapt(root, clean):
    tests = clean / "tests/Larasharp.Tests"
    project = tests / "Larasharp.Tests.csproj"
    project.write_text(project.read_text().replace("../../src/Larasharp.Host/", "../../app/"))
    shutil.copyfile(root / "tests/packages.lock.json", tests / "packages.lock.json")
    imports = ["Larasharp.Host.Bootstrap", "Larasharp.Host.Console.Commands"]
    imports.extend("Larasharp.Platform." + name for name in IMPORTS.split())
    (tests / "Imports.cs").write_text("".join(f"global using {name};\n" for name in imports))
    for path in tests.rglob("*.cs"):
        if {"obj", "bin"} & set(path.relative_to(tests).parts):
            continue
        code = re.sub(r"^using Larasharp\.(Host|Platform).*;\n", "", path.read_text(), flags=re.M)
        code = code.replace("JobRegistry.Discover(", "JobDiscovery.Discover(")
        code = code.replace("RuntimeSetup.Register(", "RuntimeCommands.Register(")
        code = code.replace("typeof(Telemetry)", "typeof(TelemetryProvider)")
        code = code.replace("protected override ", "protected internal override ")
        if path.name == "CommandTests.cs":
            code = code.replace('"tests", "Larasharp.Tests", "Demo"', '"tests", "Feature", "Demo"')
            code = code.replace("Assert.Equal(7, files.Length);", "Assert.Equal(8, files.Length);")
        path.write_text(code)


def identities(names):
    cases = {re.sub(r"^Larasharp\.Tests\.(?:\w+\.)*?(\w+Tests\.)", r"\1", name) for name in names}
    require(len(cases) == len(names), "ambiguous test name after namespace migration")
    return cases
