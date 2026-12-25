using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Broadcasting;
using Npgsql;
using StackExchange.Redis;
using StackExchange.Redis.KeyspaceIsolation;
using Xunit;

namespace Larasharp.Tests.Integration.MultiServer;

[Trait("Category", "Integration")]
public sealed class ThreeServerClusterProofTests
{
    private const string AppKey = "base64:MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";
    private const string WsKey = "proof-ws-key";
    private const string WsSecret = "proof-ws-secret-proof-ws-secret";

    /// <summary>The lock must outlive the requests between its start and the check after the kill, also on a busy machine.</summary>
    private const int LockSeconds = 8;

    /// <summary>These limits only stop a test that hangs. A busy machine may need several seconds for one request.</summary>
    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TotalLimit = TimeSpan.FromMinutes(2);
    private static readonly string SharedFileKey = new('c', 64);

    public static bool ServicesReady =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DRIVER_POSTGRES"))
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DRIVER_REDIS"));

    [Fact(Skip = "Requires disposable PostgreSQL and Redis services", SkipUnless = nameof(ServicesReady))]
    public async Task ThreeRealStarterProcessesSurviveSigkillWithPresenceJobsSchedulerLocksAndMaintenance()
    {
        var token = TestContext.Current.CancellationToken;
        var totalSw = Stopwatch.StartNew();
        var proofPrefix = "proof-" + Guid.NewGuid().ToString("N")[..10];
        var env = BuildClusterEnvironment(proofPrefix);

        var mux = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("DRIVER_REDIS")!).ConfigureAwait(true);
        await using var muxLife = mux.ConfigureAwait(true);
        var db = mux.GetDatabase().WithKeyPrefix($"application:{proofPrefix}:testing:");

        var nodes = new NodeProcess[3];
        var clients = new List<WsPresenceClient>();
        using var loadCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var httpFailures = new ConcurrentQueue<string>();
        var httpCompleted = 0;
        Task loadTask = Task.CompletedTask;

        try
        {
            for (var i = 0; i < 3; i++)
                nodes[i] = await StartNodeAsync($"node-{i}", proofPrefix, env, token).ConfigureAwait(true);

            // Connect 2 presence clients to each of the 3 servers (6 users total).
            const string channel = "presence-proof.room";
            for (var i = 0; i < 3; i++)
            {
                clients.Add(await ConnectPresenceClientAsync(nodes[i], $"u{i}a", channel, token).ConfigureAwait(true));
                clients.Add(await ConnectPresenceClientAsync(nodes[i], $"u{i}b", channel, token).ConfigureAwait(true));
            }
            var allSix = new HashSet<string>(["u0a", "u0b", "u1a", "u1b", "u2a", "u2b"], StringComparer.Ordinal);
            await WaitUntilAsync(() => clients.All(c => c.CurrentMembers().SetEquals(allSix)), TimeSpan.FromSeconds(10), token).ConfigureAwait(true);

            // Wait for 2 scheduled OnOneServer ticks first, because the victim job must still run when its server dies.
            var tickLen = 0L;
            await WaitUntilAsync(async () => (tickLen = await db.ListLengthAsync($"{proofPrefix}:sched:ticks").ConfigureAwait(false)) >= 2,
                TimeSpan.FromSeconds(15), token, () => $"ticks={tickLen}").ConfigureAwait(true);

            // Enqueue 10 normal jobs and 1 victim job that holds 4.5s on first attempt.
            for (var j = 0; j < 10; j++)
                Assert.Equal(HttpStatusCode.OK, await PostJsonAsync(nodes[j % 3].Http, "/proof/enqueue", new { jobId = $"job-{j}", holdMs = 0 }, token).ConfigureAwait(true));
            Assert.Equal(HttpStatusCode.OK, await PostJsonAsync(nodes[0].Http, "/proof/enqueue", new { jobId = "job-victim", holdMs = 4500 }, token).ConfigureAwait(true));

            // Wait until job-victim starts on a node.
            string? victimNodeName = null;
            await WaitUntilAsync(async () =>
            {
                var started = await db.ListRangeAsync($"{proofPrefix}:job:started:job-victim").ConfigureAwait(false);
                victimNodeName = started.Length > 0 ? started[0].ToString() : null;
                return victimNodeName is not null;
            }, TimeSpan.FromSeconds(15), token).ConfigureAwait(true);

            var victimIndex = Array.FindIndex(nodes, n => n.Name == victimNodeName);
            Assert.True(victimIndex >= 0, $"Victim node [{victimNodeName}] not found.");
            var survivors = nodes.Where((_, i) => i != victimIndex).ToArray();
            var victimUsers = new[] { $"u{victimIndex}a", $"u{victimIndex}b" };
            var survivorClients = clients.Where(c => !victimUsers.Contains(c.UserId, StringComparer.Ordinal)).ToArray();

            // Victim acquires and holds an 8s distributed lock; verify survivor cannot acquire it yet.
            var lockKey = $"{proofPrefix}:lock:shared";
            var lockResp = await PostJsonAsync(nodes[victimIndex].Http, "/proof/acquire-lock", new { key = lockKey, ttlSeconds = LockSeconds, hold = true }, token).ConfigureAwait(true);
            Assert.Equal(HttpStatusCode.OK, lockResp);
            var blockedResp = await PostJsonAsync(survivors[0].Http, "/proof/acquire-lock", new { key = lockKey, ttlSeconds = LockSeconds, hold = false }, token).ConfigureAwait(true);
            Assert.Equal(HttpStatusCode.Conflict, blockedResp);

            // Start concurrent steady HTTP load to the two surviving servers.
            loadTask = RunSteadyHttpLoadAsync(survivors, httpFailures, () => Interlocked.Increment(ref httpCompleted), loadCts.Token);

            // SIGKILL the victim process group without warning.
            var killSw = Stopwatch.StartNew();
            var killSlot = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 2 * 2;
            KillProcessGroup(nodes[victimIndex].Process);
            var ticksAtKill = await db.ListLengthAsync($"{proofPrefix}:sched:ticks").ConfigureAwait(true);

            // 1. Lock held by dead server is still refused before its 8s TTL expires, then granted after expiry.
            var stillBlockedResp = await PostJsonAsync(survivors[0].Http, "/proof/acquire-lock", new { key = lockKey, ttlSeconds = LockSeconds, hold = false }, token).ConfigureAwait(true);
            Assert.Equal(HttpStatusCode.Conflict, stillBlockedResp);
            await WaitUntilAsync(async () =>
                await PostJsonAsync(survivors[0].Http, "/proof/acquire-lock", new { key = lockKey, ttlSeconds = LockSeconds, hold = false }, token).ConfigureAwait(false) == HttpStatusCode.OK,
                TimeSpan.FromSeconds(LockSeconds * 2), token).ConfigureAwait(true);

            // 2. Presence members of dead server leave within 20s.
            var expectedWithoutVictim = allSix.Except(victimUsers).ToHashSet(StringComparer.Ordinal);
            await WaitUntilAsync(() => survivorClients.All(c => c.CurrentMembers().SetEquals(expectedWithoutVictim)), TimeSpan.FromSeconds(20), token).ConfigureAwait(true);
            Assert.True(killSw.Elapsed < TimeSpan.FromSeconds(20), $"Dead server presence took {killSw.Elapsed.TotalSeconds:F1}s to expire.");

            // 3. Reconnect victim clients to survivor -> cluster view is complete again (all 6).
            var reconnectedA = await ConnectPresenceClientAsync(survivors[0], victimUsers[0], channel, token).ConfigureAwait(true);
            var reconnectedB = await ConnectPresenceClientAsync(survivors[1], victimUsers[1], channel, token).ConfigureAwait(true);
            clients.Add(reconnectedA);
            clients.Add(reconnectedB);
            var liveClients = survivorClients.Concat([reconnectedA, reconnectedB]).ToArray();
            await WaitUntilAsync(() => liveClients.All(c => c.CurrentMembers().SetEquals(allSix)), TimeSpan.FromSeconds(10), token).ConfigureAwait(true);
            foreach (var c in liveClients)
            {
                var replay = c.Replay();
                Assert.Equal(0, replay.DuplicateJoins);
                Assert.Equal(0, replay.UnknownRemovals);
            }

            // 4. Every job is done, and job-victim ran twice (first on victim, second on a survivor).
            await WaitUntilAsync(async () => await db.SetLengthAsync($"{proofPrefix}:jobs:done").ConfigureAwait(false) == 11, TimeSpan.FromSeconds(15), token).ConfigureAwait(true);
            var doneJobs = (await db.SetMembersAsync($"{proofPrefix}:jobs:done").ConfigureAwait(true)).Select(v => v.ToString()).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("job-victim", doneJobs);
            Assert.Equal(11, doneJobs.Count);
            var victimAttempts = await db.StringGetAsync($"{proofPrefix}:job:attempts:job-victim").ConfigureAwait(true);
            var victimStarters = (await db.ListRangeAsync($"{proofPrefix}:job:started:job-victim").ConfigureAwait(true)).Select(v => v.ToString()).ToArray();
            Assert.Equal("2", victimAttempts.ToString());
            Assert.Equal(2, victimStarters.Length);
            Assert.Equal(victimNodeName, victimStarters[0]);
            Assert.NotEqual(victimNodeName, victimStarters[1]);

            // 5. Scheduled OnOneServer task runs once per due time with no missing slots apart from the kill moment.
            await WaitUntilAsync(async () => await db.ListLengthAsync($"{proofPrefix}:sched:ticks").ConfigureAwait(false) >= ticksAtKill + 2, TimeSpan.FromSeconds(10), token).ConfigureAwait(true);
            var allTicks = (await db.ListRangeAsync($"{proofPrefix}:sched:ticks").ConfigureAwait(true)).Select(v => v.ToString()).ToArray();
            Assert.True(allTicks.Length >= ticksAtKill + 2);
            VerifyScheduledTicks(allTicks, killSlot);

            // Stop steady HTTP load and verify concurrent requests succeeded with 0 failures.
            await loadCts.CancelAsync().ConfigureAwait(true);
            await loadTask.ConfigureAwait(true);
            Assert.Empty(httpFailures);
            Assert.True(Volatile.Read(ref httpCompleted) >= 20, $"Expected >= 20 concurrent HTTP requests, got {httpCompleted}.");

            // 6. Maintenance down on survivor 0 applies to survivor 1 within 3s, and up too.
            var (downExit, downOut) = await RuntimeProcess.ExecuteAsync(survivors[0].Workspace.FullName, "down", "testing").ConfigureAwait(true);
            Assert.True(downExit == 0, $"down command failed ({downExit}): {downOut}");
            var downSw = Stopwatch.StartNew();
            await WaitUntilAsync(async () =>
            {
                using var r = await survivors[1].Http.GetAsync(new Uri("/proof/ping", UriKind.Relative), token).ConfigureAwait(false);
                return r.StatusCode == HttpStatusCode.ServiceUnavailable;
            }, TimeSpan.FromSeconds(3), token).ConfigureAwait(true);
            Assert.True(downSw.Elapsed < TimeSpan.FromSeconds(3));

            var (upExit, upOut) = await RuntimeProcess.ExecuteAsync(survivors[0].Workspace.FullName, "up", "testing").ConfigureAwait(true);
            Assert.True(upExit == 0, $"up command failed ({upExit}): {upOut}");
            var upSw = Stopwatch.StartNew();
            await WaitUntilAsync(async () =>
            {
                using var r = await survivors[1].Http.GetAsync(new Uri("/proof/ping", UriKind.Relative), token).ConfigureAwait(false);
                return r.StatusCode == HttpStatusCode.OK;
            }, TimeSpan.FromSeconds(3), token).ConfigureAwait(true);
            Assert.True(upSw.Elapsed < TimeSpan.FromSeconds(3));

            Assert.True(totalSw.Elapsed < TotalLimit, $"Three-server proof took {totalSw.Elapsed.TotalSeconds:F1}s (limit {TotalLimit.TotalSeconds}s).");
        }
        finally
        {
            await loadCts.CancelAsync().ConfigureAwait(true);
            try { await loadTask.ConfigureAwait(true); } catch (OperationCanceledException) { }
            foreach (var client in clients)
                await client.DisposeAsync().ConfigureAwait(true);
            foreach (var node in nodes)
            {
                if (node is not null)
                    node.Dispose();
            }
        }
    }

    [Fact(Skip = "Requires disposable PostgreSQL and Redis services", SkipUnless = nameof(ServicesReady))]
    public async Task NodeEndsWhenTheTestProcessIsGone()
    {
        var token = TestContext.Current.CancellationToken;
        var proofPrefix = "proof-" + Guid.NewGuid().ToString("N")[..10];
        using var node = await StartNodeAsync("node-0", proofPrefix, BuildClusterEnvironment(proofPrefix), token).ConfigureAwait(true);

        // The system closes this pipe too when it ends the test process.
        node.Process.StandardInput.Close();

        await node.Process.WaitForExitAsync(token).WaitAsync(RequestLimit, token).ConfigureAwait(true);
    }

    private static Dictionary<string, string> BuildClusterEnvironment(string proofPrefix)
    {
        var pg = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_NAME"] = proofPrefix,
            ["APP_ENV"] = "testing",
            ["APP_MULTI_SERVER"] = "true",
            ["APP_KEY"] = AppKey,
            ["DB_CONNECTION"] = "pgsql",
            ["DB_HOST"] = pg.Host ?? "127.0.0.1",
            ["DB_PORT"] = pg.Port.ToString(CultureInfo.InvariantCulture),
            ["DB_DATABASE"] = pg.Database ?? "postgres",
            ["DB_USERNAME"] = pg.Username ?? "postgres",
            ["DB_PASSWORD"] = pg.Password ?? "",
            ["CACHE_STORE"] = "redis",
            ["MAINTENANCE_DRIVER"] = "cache",
            ["QUEUE_CONNECTION"] = "redis",
            ["REDIS_QUEUE_RETRY_AFTER"] = "6",
            ["FILESYSTEM_DISK"] = "local",
            ["FILESYSTEM_SHARED"] = "true",
            ["FILESYSTEM_KEY"] = SharedFileKey,
            ["BROADCAST_CONNECTION"] = "websocket",
            ["BROADCAST_WEBSOCKET_KEY"] = WsKey,
            ["BROADCAST_WEBSOCKET_SECRET"] = WsSecret,
            ["BROADCAST_REDIS_PREFIX"] = proofPrefix + ":",
            ["REDIS_CONNECTION"] = Environment.GetEnvironmentVariable("DRIVER_REDIS")!,
        };
    }

    private static async Task<NodeProcess> StartNodeAsync(
        string nodeName, string proofPrefix, IReadOnlyDictionary<string, string> env, CancellationToken token)
    {
        var workspace = RuntimeProcess.CreateWorkspace($"cluster-{nodeName}-");
        TestEnvFile.Write(workspace.FullName, env);
        var dll = typeof(ThreeServerClusterProofTests).Assembly.Location;
        var useSetsid = OperatingSystem.IsLinux();
        var startInfo = new ProcessStartInfo(useSetsid ? "setsid" : "dotnet")
        {
            WorkingDirectory = workspace.FullName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (useSetsid)
        {
            startInfo.ArgumentList.Add("-w");
            startInfo.ArgumentList.Add("dotnet");
        }
        startInfo.ArgumentList.Add("exec");
        startInfo.ArgumentList.Add(dll);
        startInfo.ArgumentList.Add("--cluster-node");
        startInfo.ArgumentList.Add(workspace.FullName);
        startInfo.ArgumentList.Add(nodeName);
        startInfo.ArgumentList.Add(proofPrefix);

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start {nodeName}.");
        }
        catch
        {
            try { workspace.Delete(recursive: true); } catch (IOException) { }
            throw;
        }
        try
        {
            var readyUrl = await WaitForReadyLineAsync(process, nodeName, token).ConfigureAwait(false);
            return new NodeProcess(nodeName, process, workspace, readyUrl);
        }
        catch
        {
            KillProcessGroup(process);
            process.Dispose();
            try { workspace.Delete(recursive: true); } catch (IOException) { }
            throw;
        }
    }

    private static async Task<string> WaitForReadyLineAsync(Process process, string nodeName, CancellationToken token)
    {
        var stderr = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                stderr.AppendLine(line);
        }, CancellationToken.None);

        var stdout = new StringBuilder();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        while (await process.StandardOutput.ReadLineAsync(cts.Token).ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("READY ", StringComparison.Ordinal))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is not null) { }
                    }
                    catch (ObjectDisposedException) { }
                }, CancellationToken.None);
                return line["READY ".Length..].Trim();
            }
            stdout.AppendLine(line);
        }
        await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        await stderrTask.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
        throw new InvalidOperationException($"Node {nodeName} exited before READY (exit={process.ExitCode}).\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
    }

    private static void KillProcessGroup(Process process)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                using var killer = Process.Start(new ProcessStartInfo("kill", ["-9", $"-{process.Id}"])
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                });
                killer?.WaitForExit(3000);
            }
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            process.WaitForExit(3000);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    private static void VerifyScheduledTicks(string[] allTicks, long killSlot)
    {
        var countsBySecond = allTicks.GroupBy(static t => long.Parse(t.Split(':')[0], CultureInfo.InvariantCulture))
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.All(countsBySecond.Values, count => Assert.Equal(1, count));

        var ordered = countsBySecond.Keys.Order().ToArray();
        var missing = new List<long>();
        for (var slot = ordered[0]; slot <= ordered[^1]; slot += 2)
        {
            if (!countsBySecond.ContainsKey(slot))
                missing.Add(slot);
        }
        Assert.True(missing.Count <= 1, $"Expected at most 1 missing scheduled slot around kill ({killSlot}), missing: {string.Join(',', missing)}.");
        Assert.All(missing, slot => Assert.True(Math.Abs(slot - killSlot) <= 2, $"Missing scheduled slot {slot} was outside kill window ({killSlot})."));
    }

    private static Task RunSteadyHttpLoadAsync(
        NodeProcess[] survivors, ConcurrentQueue<string> failures, Action onSuccess, CancellationToken token) =>
        Task.WhenAll(Enumerable.Range(0, 4).Select(w => RunHttpWorkerAsync(w, survivors, failures, onSuccess, token)));

    private static async Task RunHttpWorkerAsync(
        int workerIndex, NodeProcess[] survivors, ConcurrentQueue<string> failures, Action onSuccess, CancellationToken token)
    {
        var i = workerIndex;
        while (!token.IsCancellationRequested)
        {
            var target = survivors[i++ % survivors.Length];
            try
            {
                using var response = await target.Http.GetAsync(new Uri("/proof/ping", UriKind.Relative), token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK)
                    failures.Enqueue($"{target.Name} returned {(int)response.StatusCode}");
                else
                    onSuccess();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures.Enqueue($"{target.Name} threw {ex.GetType().Name}: {ex.Message}");
            }
            try { await Task.Delay(50, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    private static async Task<HttpStatusCode> PostJsonAsync(HttpClient http, string path, object body, CancellationToken token)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(new Uri(path, UriKind.Relative), content, token).ConfigureAwait(false);
        return response.StatusCode;
    }

    private static async Task<WsPresenceClient> ConnectPresenceClientAsync(
        NodeProcess node, string userId, string channel, CancellationToken token)
    {
        var wsUri = new Uri(node.BaseUrl.Replace("http://", "ws://", StringComparison.Ordinal) + $"/app/{WsKey}?protocol=7");
        var client = new WsPresenceClient(userId, channel);
        await client.ConnectAsync(wsUri, token).ConfigureAwait(false);
        client.StartReceiveLoop();

        var socketId = await client.SocketId.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
        using var authReq = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth");
        authReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userId);
        authReq.Content = new StringContent(JsonSerializer.Serialize(new { channel_name = channel, socket_id = socketId }), Encoding.UTF8, "application/json");
        using var authResp = await node.Http.SendAsync(authReq, token).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, authResp.StatusCode);
        using var authDoc = JsonDocument.Parse(await authResp.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        var auth = authDoc.RootElement.GetProperty("auth").GetString()!;
        var channelData = authDoc.RootElement.GetProperty("channel_data").GetString()!;

        var subPayload = JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel, auth, channel_data = channelData } });
        await client.SendAsync(subPayload, token).ConfigureAwait(false);
        await client.Subscribed.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
        return client;
    }

    private static Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken token) =>
        WaitUntilAsync(() => Task.FromResult(condition()), timeout, token);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken token, Func<string>? detail = null)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition().ConfigureAwait(false))
                return;
            await Task.Delay(50, token).ConfigureAwait(false);
        }
        Assert.True(await condition().ConfigureAwait(false), $"Condition timed out after {timeout.TotalSeconds:F1}s. {detail?.Invoke()}");
    }

    private sealed class NodeProcess(string name, Process process, DirectoryInfo workspace, string baseUrl) : IDisposable
    {
        public string Name => name;
        public Process Process => process;
        public DirectoryInfo Workspace => workspace;
        public HttpClient Http { get; } = new() { BaseAddress = new Uri(baseUrl), Timeout = RequestLimit };
        public string BaseUrl => baseUrl;

        public void Dispose()
        {
            KillProcessGroup(process);
            Http.Dispose();
            process.Dispose();
            try { workspace.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private sealed class WsPresenceClient(string userId, string channel) : IAsyncDisposable
    {
        private readonly ClientWebSocket socket = new();
        private readonly ConcurrentQueue<string> frames = new();
        private readonly TaskCompletionSource<string> socketIdTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource subscribedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource cts = new();
        private Task receiveTask = Task.CompletedTask;

        public string UserId => userId;
        public Task<string> SocketId => socketIdTcs.Task;
        public Task Subscribed => subscribedTcs.Task;

        public Task ConnectAsync(Uri uri, CancellationToken token) => socket.ConnectAsync(uri, token);

        public Task SendAsync(string payload, CancellationToken token) =>
            socket.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, endOfMessage: true, token);

        public void StartReceiveLoop() => receiveTask = Task.Run(ReceiveLoopAsync);

        public (HashSet<string> Members, int DuplicateJoins, int UnknownRemovals) Replay() =>
            BroadcastPresenceTestSupport.ReplayPusherPresence(frames.Where(f => f.Contains(channel, StringComparison.Ordinal)).ToArray());

        public HashSet<string> CurrentMembers() => Replay().Members;

        private async Task ReceiveLoopAsync()
        {
            var buffer = new byte[16 * 1024];
            using var ms = new MemoryStream();
            try
            {
                while (!cts.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    ms.SetLength(0);
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await socket.ReceiveAsync(buffer, cts.Token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                            return;
                        await ms.WriteAsync(buffer.AsMemory(0, result.Count), cts.Token).ConfigureAwait(false);
                    } while (!result.EndOfMessage);

                    var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    frames.Enqueue(text);
                    var root = JsonElement.Parse(text);
                    var ev = root.GetProperty("event").GetString();
                    if (ev == "pusher:connection_established")
                        socketIdTcs.TrySetResult(JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("socket_id").GetString()!);
                    else if (ev == "pusher_internal:subscription_succeeded")
                        subscribedTcs.TrySetResult();
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
            {
                // Closed or victim server killed.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await cts.CancelAsync().ConfigureAwait(false);
            try { socket.Abort(); } catch (ObjectDisposedException) { }
            await receiveTask.ConfigureAwait(false);
            socket.Dispose();
            cts.Dispose();
        }
    }
}
