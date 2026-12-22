using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using StackExchange.Redis;

namespace Larasharp.Tests.Unit.Redis;

internal sealed class InMemoryRedisHost
{
    private readonly Dictionary<string, string> strings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimeSpan?> expiries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> hashes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> lists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> sets = new(StringComparer.Ordinal);
    private readonly List<(RedisChannel Pattern, Action<RedisChannel, RedisValue> Handler)> subscriptions = [];
    private readonly Dictionary<string, string> loadedScripts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<object?[]?, object?>> databaseDispatch;

    public InMemoryRedisHost() => databaseDispatch = new(StringComparer.Ordinal)
    {
        [nameof(IDatabase.PingAsync)] = _ => PingError is not null
            ? Task.FromException<TimeSpan>(PingError)
            : Task.FromResult(TimeSpan.FromMilliseconds(1)),
        [nameof(IDatabase.StringGetAsync)] = args => HandleStringGet(args!),
        [nameof(IDatabase.StringSetAsync)] = args => HandleStringSet(args!),
        [nameof(IDatabase.KeyDeleteAsync)] = args => HandleKeyDelete(args!),
        [nameof(IDatabase.KeyExistsAsync)] = args => Task.FromResult(KeyExists(KeyStr(args![0]))),
        [nameof(IDatabase.KeyExpireAsync)] = args => HandleExpire(KeyStr(args![0]), (TimeSpan?)args[1]),
        [nameof(IDatabase.KeyPersistAsync)] = args => Task.FromResult(expiries.Remove(KeyStr(args![0]))),
        [nameof(IDatabase.KeyTimeToLiveAsync)] = args => Task.FromResult(expiries.TryGetValue(KeyStr(args![0]), out var ttl) ? ttl : null),
        [nameof(IDatabase.StringIncrementAsync)] = args => HandleDelta(KeyStr(args![0]), Convert.ToInt64(args[1], System.Globalization.CultureInfo.InvariantCulture)),
        [nameof(IDatabase.StringDecrementAsync)] = args => HandleDelta(KeyStr(args![0]), -Convert.ToInt64(args[1], System.Globalization.CultureInfo.InvariantCulture)),
        [nameof(IDatabase.HashSetAsync)] = args => HandleHashSet(KeyStr(args![0]), ValStr(args[1]), ValStr(args[2])),
        [nameof(IDatabase.HashGetAsync)] = args => HandleHashGet(KeyStr(args![0]), ValStr(args[1])),
        [nameof(IDatabase.HashGetAllAsync)] = args => HandleHashGetAll(KeyStr(args![0])),
        [nameof(IDatabase.HashDeleteAsync)] = args => HandleHashDelete(KeyStr(args![0]), ValStr(args[1])),
        [nameof(IDatabase.ListLeftPushAsync)] = args => HandleListPush(KeyStr(args![0]), ValStr(args[1]), left: true),
        [nameof(IDatabase.ListRightPushAsync)] = args => HandleListPush(KeyStr(args![0]), ValStr(args[1]), left: false),
        [nameof(IDatabase.ListLeftPopAsync)] = args => HandleListPop(KeyStr(args![0]), left: true),
        [nameof(IDatabase.ListRightPopAsync)] = args => HandleListPop(KeyStr(args![0]), left: false),
        [nameof(IDatabase.ListRangeAsync)] = args => HandleListRange(KeyStr(args![0]), (long)args[1]!, (long)args[2]!),
        [nameof(IDatabase.SetAddAsync)] = args => HandleSetAdd(KeyStr(args![0]), ValStr(args[1])),
        [nameof(IDatabase.SetRemoveAsync)] = args => HandleSetRemove(KeyStr(args![0]), ValStr(args[1])),
        [nameof(IDatabase.SetContainsAsync)] = args => HandleSetContains(KeyStr(args![0]), ValStr(args[1])),
        [nameof(IDatabase.SetMembersAsync)] = args => HandleSetMembers(KeyStr(args![0])),
        [nameof(IDatabase.ScriptEvaluateAsync)] = args => HandleScriptEvaluate(args!),
        [nameof(IDatabase.CreateBatch)] = _ => CreateBatch(),
        [nameof(IDatabase.CreateTransaction)] = _ => CreateTransaction(),
        ["get_Multiplexer"] = _ => CreateMultiplexer(),
    };

    public List<string> Commands { get; } = [];
    public List<(string Key, RedisValue[] Values)> LastEval { get; } = [];
    public List<byte[]> EvalShaHashes { get; } = [];
    public List<string> EvalScripts { get; } = [];
    public List<int> RequestedDatabases { get; } = [];
    public List<string> ScannedPatterns { get; } = [];
    public List<string> SubscribedPatterns { get; } = [];
    public int DefaultDatabase { get; set; }
    public bool BatchExecuted { get; private set; }
    public bool TransactionResult { get; set; } = true;
    public Exception? NextCommandError { get; set; }
    public Exception? PingError { get; set; }
    public Func<string, RedisKey[], RedisValue[], RedisResult>? OnEvaluate { get; set; }
    public Func<byte[], RedisKey[], RedisValue[], RedisResult>? OnEvaluateSha { get; set; }
    public Func<RedisChannel, Exception?>? SubscribeError { get; set; }
    public Func<RedisChannel, Exception?>? UnsubscribeError { get; set; }
    public Func<RedisChannel, Task>? OnUnsubscribe { get; set; }
    public List<IServer> Servers { get; } = [];
    public bool Disposed { get; private set; }
    public Exception? DisposeError { get; set; }

    public IConnectionMultiplexer CreateMultiplexer() =>
        FakeRedisProxy.Create<IConnectionMultiplexer>(HandleMultiplexer);

    public IDatabase CreateDatabase(int db = -1)
    {
        var resolvedDb = db < 0 ? DefaultDatabase : db;
        return FakeRedisProxy.Create<IDatabase>((method, args) =>
            method.Name == "get_Database" ? resolvedDb : HandleDatabase(method, args));
    }

    public ISubscriber CreateSubscriber() =>
        FakeRedisProxy.Create<ISubscriber>(HandleSubscriber);

    public IServer CreateServer(bool connected, bool replica, IEnumerable<string> keys, Exception? errorAfterFirst = null) =>
        FakeRedisProxy.Create<IServer>((method, args) => method.Name switch
        {
            "get_IsConnected" => connected,
            "get_IsReplica" => replica,
            nameof(IServer.KeysAsync) => RecordAndEnumerateKeys(keys, args?[1] is RedisValue rv ? rv.ToString() : "*", errorAfterFirst),
            _ => throw new NotSupportedException(method.Name),
        });

    private IAsyncEnumerable<RedisKey> RecordAndEnumerateKeys(IEnumerable<string> keys, string pattern, Exception? errorAfterFirst)
    {
        ScannedPatterns.Add(pattern);
        return EnumerateKeysAsync(keys, pattern, errorAfterFirst);
    }

    public int SubscriptionCount => subscriptions.Count;

    public void SeedKey(string rawKey, string value) => strings[rawKey] = value;

    private object? HandleMultiplexer(MethodInfo method, object?[]? args)
    {
        if (method.Name == nameof(IAsyncDisposable.DisposeAsync))
        {
            Disposed = true;
            return DisposeError is not null ? new ValueTask(Task.FromException(DisposeError)) : ValueTask.CompletedTask;
        }

        return method.Name switch
        {
            nameof(IConnectionMultiplexer.GetDatabase) => OpenDatabase(args),
            nameof(IConnectionMultiplexer.GetSubscriber) => CreateSubscriber(),
            nameof(IConnectionMultiplexer.GetServers) => Servers.ToArray(),
            nameof(IDisposable.Dispose) => MarkDisposed(),
            _ => throw new NotSupportedException(method.Name),
        };
    }

    private IDatabase OpenDatabase(object?[]? args)
    {
        var requested = args is { Length: > 0 } && args[0] is int index ? index : -1;
        RequestedDatabases.Add(requested);
        return CreateDatabase(requested);
    }

    private object? MarkDisposed()
    {
        Disposed = true;
        return null;
    }

    private object? HandleDatabase(MethodInfo method, object?[]? args)
    {
        Commands.Add(method.Name);
        if (NextCommandError is { } error)
        {
            NextCommandError = null;
            return FaultedTask(method.ReturnType, error);
        }

        if (databaseDispatch.TryGetValue(method.Name, out var action))
            return action(args);
        throw new NotSupportedException(method.Name);
    }

    private object HandleStringGet(object?[] args)
    {
        if (args[0] is RedisKey[] keys)
        {
            var values = Array.ConvertAll(keys, key =>
                strings.TryGetValue(key.ToString(), out var value) ? (RedisValue)value : RedisValue.Null);
            return Task.FromResult(values);
        }

        return Task.FromResult(strings.TryGetValue(KeyStr(args[0]), out var single) ? (RedisValue)single : RedisValue.Null);
    }

    private Task<bool> HandleStringSet(object?[] args)
    {
        if (args[0] is KeyValuePair<RedisKey, RedisValue>[] pairs)
        {
            var when = (When)args[1]!;
            if (when == When.NotExists && pairs.Any(pair => strings.ContainsKey(pair.Key.ToString())))
                return Task.FromResult(false);
            foreach (var pair in pairs)
                strings[pair.Key.ToString()] = pair.Value.ToString();
            return Task.FromResult(true);
        }

        var key = KeyStr(args[0]);
        var value = ValStr(args[1]);
        var expiry = ExtractExpiry(args);
        var condition = ExtractWhen(args);
        if (condition == When.NotExists && strings.ContainsKey(key))
            return Task.FromResult(false);
        strings[key] = value;
        if (expiry is { } ttl)
            expiries[key] = ttl;
        return Task.FromResult(true);
    }

    private static TimeSpan? ExtractExpiry(object?[] args)
    {
        foreach (var arg in args)
        {
            if (arg is TimeSpan ts)
                return ts;
        }

        return null;
    }

    private static When ExtractWhen(object?[] args)
    {
        foreach (var arg in args)
        {
            if (arg is When when)
                return when;
        }

        return When.Always;
    }

    private object HandleKeyDelete(object?[] args)
    {
        if (args[0] is RedisKey[] keys)
        {
            long deleted = 0;
            foreach (var key in keys)
            {
                if (DeleteOne(key.ToString()))
                    deleted++;
            }

            return Task.FromResult(deleted);
        }

        return Task.FromResult(DeleteOne(KeyStr(args[0])));
    }

    private bool DeleteOne(string key)
    {
        var removed = strings.Remove(key) | hashes.Remove(key) | lists.Remove(key) | sets.Remove(key);
        expiries.Remove(key);
        return removed;
    }

    private bool KeyExists(string key) =>
        strings.ContainsKey(key) || hashes.ContainsKey(key) || lists.ContainsKey(key) || sets.ContainsKey(key);

    private Task<bool> HandleExpire(string key, TimeSpan? ttl)
    {
        if (!KeyExists(key))
            return Task.FromResult(false);
        expiries[key] = ttl;
        return Task.FromResult(true);
    }

    private Task<long> HandleDelta(string key, long delta)
    {
        var current = strings.TryGetValue(key, out var raw) ? long.Parse(raw, System.Globalization.CultureInfo.InvariantCulture) : 0L;
        var next = current + delta;
        strings[key] = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Task.FromResult(next);
    }

    private Task<bool> HandleHashSet(string key, string field, string value)
    {
        if (!hashes.TryGetValue(key, out var map))
            hashes[key] = map = new Dictionary<string, string>(StringComparer.Ordinal);
        var created = !map.ContainsKey(field);
        map[field] = value;
        return Task.FromResult(created);
    }

    private Task<RedisValue> HandleHashGet(string key, string field) =>
        Task.FromResult(hashes.TryGetValue(key, out var map) && map.TryGetValue(field, out var value)
            ? (RedisValue)value
            : RedisValue.Null);

    private Task<HashEntry[]> HandleHashGetAll(string key)
    {
        if (!hashes.TryGetValue(key, out var map))
            return Task.FromResult(Array.Empty<HashEntry>());
        return Task.FromResult(map.Select(pair => new HashEntry(pair.Key, pair.Value)).ToArray());
    }

    private Task<bool> HandleHashDelete(string key, string field) =>
        Task.FromResult(hashes.TryGetValue(key, out var map) && map.Remove(field));

    private Task<long> HandleListPush(string key, string value, bool left)
    {
        if (!lists.TryGetValue(key, out var list))
            lists[key] = list = [];
        if (left)
            list.Insert(0, value);
        else
            list.Add(value);
        return Task.FromResult((long)list.Count);
    }

    private Task<RedisValue> HandleListPop(string key, bool left)
    {
        if (!lists.TryGetValue(key, out var list) || list.Count == 0)
            return Task.FromResult(RedisValue.Null);
        var index = left ? 0 : list.Count - 1;
        var value = list[index];
        list.RemoveAt(index);
        return Task.FromResult((RedisValue)value);
    }

    private Task<RedisValue[]> HandleListRange(string key, long start, long stop)
    {
        if (!lists.TryGetValue(key, out var list) || list.Count == 0)
            return Task.FromResult(Array.Empty<RedisValue>());
        var from = (int)Math.Max(0, start < 0 ? list.Count + start : start);
        var to = (int)Math.Min(list.Count - 1, stop < 0 ? list.Count + stop : stop);
        if (from > to)
            return Task.FromResult(Array.Empty<RedisValue>());
        var slice = list.GetRange(from, to - from + 1);
        return Task.FromResult(slice.Select(item => (RedisValue)item).ToArray());
    }

    private Task<bool> HandleSetAdd(string key, string member)
    {
        if (!sets.TryGetValue(key, out var set))
            sets[key] = set = new HashSet<string>(StringComparer.Ordinal);
        return Task.FromResult(set.Add(member));
    }

    private Task<bool> HandleSetRemove(string key, string member) =>
        Task.FromResult(sets.TryGetValue(key, out var set) && set.Remove(member));

    private Task<bool> HandleSetContains(string key, string member) =>
        Task.FromResult(sets.TryGetValue(key, out var set) && set.Contains(member));

    private Task<RedisValue[]> HandleSetMembers(string key) =>
        Task.FromResult(sets.TryGetValue(key, out var set)
            ? set.Select(item => (RedisValue)item).ToArray()
            : Array.Empty<RedisValue>());

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "Test double simulates Redis EVALSHA SHA-1 script caching.")]
    private Task<RedisResult> HandleScriptEvaluate(object?[] args)
    {
        var keys = (RedisKey[]?)args[1] ?? [];
        var values = (RedisValue[]?)args[2] ?? [];
        LastEval.Add((keys.Length > 0 ? keys[0].ToString() : "", values));

        if (args[0] is byte[] sha)
        {
            EvalShaHashes.Add(sha);
            if (OnEvaluateSha is not null)
                return Task.FromResult(OnEvaluateSha(sha, keys, values));
            var hex = Convert.ToHexStringLower(sha);
            if (!loadedScripts.TryGetValue(hex, out var cachedScript))
            {
#pragma warning disable CS0618
                return Task.FromException<RedisResult>(new RedisServerException("NOSCRIPT No matching script. Please use EVAL."));
#pragma warning restore CS0618
            }
            return Task.FromResult(OnEvaluate is not null ? OnEvaluate(cachedScript, keys, values) : RedisResult.Create(1));
        }

        var script = (string)args[0]!;
        EvalScripts.Add(script);
        loadedScripts[Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(script)))] = script;
        return Task.FromResult(OnEvaluate is not null ? OnEvaluate(script, keys, values) : RedisResult.Create(1));
    }

    private IBatch CreateBatch() =>
        FakeRedisProxy.Create<IBatch>((method, args) => method.Name switch
        {
            nameof(IBatch.Execute) => MarkBatchExecuted(),
            _ => HandleDatabase(method, args),
        });

    private object? MarkBatchExecuted()
    {
        BatchExecuted = true;
        return null;
    }

    private ITransaction CreateTransaction() =>
        FakeRedisProxy.Create<ITransaction>((method, args) => method.Name switch
        {
            nameof(ITransaction.ExecuteAsync) => Task.FromResult(TransactionResult),
            _ => HandleDatabase(method, args),
        });

    private object? HandleSubscriber(MethodInfo method, object?[]? args) => method.Name switch
    {
        nameof(ISubscriber.PublishAsync) => HandlePublish((RedisChannel)args![0]!, (RedisValue)args[1]!),
        nameof(ISubscriber.SubscribeAsync) => HandleSubscribe((RedisChannel)args![0]!, (Action<RedisChannel, RedisValue>)args[1]!),
        nameof(ISubscriber.UnsubscribeAsync) => HandleUnsubscribe((RedisChannel)args![0]!, (Action<RedisChannel, RedisValue>)args[1]!),
        _ => throw new NotSupportedException(method.Name),
    };

    private Task<long> HandlePublish(RedisChannel channel, RedisValue payload)
    {
        var delivered = 0L;
        foreach (var (sub, callback) in subscriptions.ToArray())
        {
            if (Matches(sub, channel))
            {
                callback(channel, payload);
                delivered++;
            }
        }

        return Task.FromResult(delivered);
    }

    private Task HandleSubscribe(RedisChannel channel, Action<RedisChannel, RedisValue> handler)
    {
        if (SubscribeError?.Invoke(channel) is { } err)
            return Task.FromException(err);
        if (channel.IsPattern)
            SubscribedPatterns.Add(channel.ToString());
        subscriptions.Add((channel, handler));
        return Task.CompletedTask;
    }

    private async Task HandleUnsubscribe(RedisChannel channel, Action<RedisChannel, RedisValue> handler)
    {
        if (OnUnsubscribe is not null)
            await OnUnsubscribe(channel).ConfigureAwait(false);
        subscriptions.RemoveAll(item => item.Pattern == channel && ReferenceEquals(item.Handler, handler));
        if (UnsubscribeError?.Invoke(channel) is { } err)
            throw err;
    }

    private static bool Matches(RedisChannel sub, RedisChannel channel)
    {
        var subText = sub.ToString();
        var chText = channel.ToString();
        if (!sub.IsPattern)
            return string.Equals(subText, chText, StringComparison.Ordinal);
        return GlobMatch(subText, chText);
    }

    private static bool GlobMatch(string pattern, string text)
    {
        var regex = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (ch == '\\' && i + 1 < pattern.Length)
                regex.Append(Regex.Escape(pattern[++i].ToString()));
            else if (ch == '*')
                regex.Append(".*");
            else if (ch == '?')
                regex.Append('.');
            else if (ch == '[')
                i = AppendCharClass(pattern, i, regex);
            else
                regex.Append(Regex.Escape(ch.ToString()));
        }
        regex.Append('$');
        return Regex.IsMatch(text, regex.ToString(), RegexOptions.CultureInvariant);
    }

    private static int AppendCharClass(string pattern, int start, StringBuilder regex)
    {
        var relClose = pattern.AsSpan(start + 1).IndexOf(']');
        if (relClose < 0)
        {
            regex.Append("\\[");
            return start;
        }
        var close = start + 1 + relClose;
        regex.Append('[').Append(pattern, start + 1, close - start - 1).Append(']');
        return close;
    }

    private static async IAsyncEnumerable<RedisKey> EnumerateKeysAsync(
        IEnumerable<string> keys,
        string pattern,
        Exception? errorAfterFirst,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var yielded = 0;
        foreach (var key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            if (!GlobMatch(pattern, key))
                continue;
            yield return (RedisKey)key;
            yielded++;
            if (errorAfterFirst is not null && yielded == 1)
                throw errorAfterFirst;
        }
    }

    private static object FaultedTask(Type returnType, Exception error)
    {
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var generic = typeof(Task).GetMethod(nameof(Task.FromException), 1, [typeof(Exception)])!
                .MakeGenericMethod(returnType.GetGenericArguments()[0]);
            return generic.Invoke(null, [error])!;
        }

        return Task.FromException(error);
    }

    private static string KeyStr(object? arg) => ((RedisKey)arg!).ToString();
    private static string ValStr(object? arg) => ((RedisValue)arg!).ToString();
}
