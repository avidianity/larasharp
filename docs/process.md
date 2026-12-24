# Process

`Larasharp.Process` provides fluent external process execution, injection-safe argument lists, pipelines, concurrent pools, execution and idle timeouts, and zero-dependency telemetry.
Resolve `IProcessFactory` from dependency injection or access `ServiceScope.Services.Process`.

## Running Processes

Use `RunAsync` to execute a shell command or an injection-safe executable and argument list:

```csharp
var version = await process.RunAsync("dotnet", ["--version"]);

if (version.Successful)
{
    Console.WriteLine(version.Output.Trim());
}
```

Use `WithArguments` or the `(fileName, arguments)` overloads whenever values come from user input so arguments pass directly to the operating system without shell interpolation.
Shell command overloads run through `/bin/sh -c` on Unix platforms and `cmd.exe /d /s /c` on Windows.

Inspect results with `Successful`, `Failed`, `ExitCode`, `Output`, `ErrorOutput`, `SeeInOutput`, `SeeInErrorOutput`, `Throw`, and `ThrowIf`:

```csharp
var result = await process.RunAsync("dotnet", ["--version"]);
result.Throw();
```

`Throw()` and `ThrowIf(true)` raise `ProcessFailedException` containing the command, exit code, and `IProcessResult` when the process exits non-zero.

## Configuring Execution

`PendingProcess` is immutable and chainable so base configurations can be reused safely across calls:

```csharp
var result = await process
    .Path("/srv/app")
    .Env(new Dictionary<string, string?> { ["APP_MODE"] = "ci", ["UNUSED_VAR"] = null })
    .Input("payload\n")
    .Timeout(TimeSpan.FromSeconds(15))
    .IdleTimeout(TimeSpan.FromSeconds(5))
    .RunAsync("dotnet", ["--info"]);
```

Processes default to a 60-second execution timeout unless `Timeout(...)` or `Forever()` is configured.
Passing `null` for an environment variable removes that variable from the child process environment.
Call `Quietly()` to suppress streaming output callbacks while still capturing `Output` and `ErrorOutput` on the result.
When an execution or idle timeout expires, Larasharp kills the process tree and throws `ProcessTimedOutException`.
After the process exits or is killed, Larasharp stops reading output once a background grandchild holding the pipes stays silent for 250 milliseconds, so a detached child cannot stall the result.
A busy thread pool extends that wait, up to 5 seconds, so output that the process already wrote is not lost.
If an output callback throws, Larasharp keeps draining output so the child never blocks on a full pipe, stops calling the callback and rethrows the first callback exception from `RunAsync` or `WaitAsync`.

## Asynchronous Execution

Use `Start` to launch a process in the background and inspect incremental output or wait for readiness:

```csharp
var invoked = process.Start("dotnet", ["--info"]);
var pid = invoked.Id;
var chunk = invoked.LatestOutput();
var result = await invoked.WaitAsync(cancellationToken);
```

Use `WaitUntilAsync` to resolve as soon as an output callback returns `true` while the process continues running in the background.
Call `Stop()` to terminate the process and its child process tree.

## Pipelines

Use `PipeAsync` to chain the standard output of each step into the standard input of the next step:

```csharp
var result = await process.PipeAsync(pipe =>
{
    pipe.Command("echo hello world");
    pipe.Command("tr a-z A-Z");
});
```

Execution stops immediately and returns the failing `IProcessResult` if any step exits with a non-zero exit code.

## Concurrent Pools

Use `ConcurrentlyAsync` to run multiple named or indexed processes in parallel:

```csharp
var results = await process.ConcurrentlyAsync(pool =>
{
    pool.As("version").WithArguments("dotnet", ["--version"]);
    pool.As("info").WithArguments("dotnet", ["--list-runtimes"]);
});

var versionOutput = results["version"].Output;
var firstOutput = results[0].Output;
var allSucceeded = results.Successful;
```

Pass an optional `(type, data, key)` output callback to observe streamed output tagged with each entry's key or index.

## Testing with ProcessFake

`Larasharp.Testing` includes `ProcessFake` for stubbing commands with `Str.Is` wildcards, sequences, stray process guards, and assertions:

```csharp
var fake = new ProcessFake()
    .Fake("git status*", ProcessFake.Result(output: "nothing to commit\n"))
    .FakeSequence("deploy *", ProcessFake.Result(exitCode: 1, errorOutput: "retry"), ProcessFake.Result(output: "ok"))
    .PreventStrayProcesses();

fake.Install(services);
var factory = fake.CreateFactory();

var result = await factory.RunAsync("git status --short");
fake.AssertRan("git status*");
fake.AssertRanTimes("git status*", 1);
fake.AssertNotRan("rm *");
```

Call `ProcessFake.Register(services)` or `fake.Install(services)` to replace `IProcessRunner` and `IProcessFactory` in dependency injection.

## Telemetry

`Larasharp.Process` emits standard `System.Diagnostics` spans and metrics under the `Larasharp.Process` source and meter:
- Spans: `process.execute` with tags `process.executable` and `process.exit_code` (plus `error.type` on exceptions).
- Metrics: `process.executions`, `process.failures`, and `process.duration` (ms) tagged with `process.executable`.
Only the executable filename is recorded, and command arguments, environment variables, and standard input are never attached to spans or metrics.
