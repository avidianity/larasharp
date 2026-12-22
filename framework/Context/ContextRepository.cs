using Larasharp.Framework.Context.Contracts;

namespace Larasharp.Framework.Context;

/// <summary>Async-flow-isolated context repository storing visible and hidden contextual data.</summary>
public sealed class ContextRepository : IContextRepository
{
    private static readonly IReadOnlyDictionary<string, object?> EmptyDictionary =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    private readonly AsyncLocal<ContextState?> current = new();
    private readonly Lock hooksGate = new();
    private readonly List<Action<IContextRepository>> dehydratingHooks = [];
    private readonly List<Action<IContextRepository>> hydratedHooks = [];

    public IContextRepository Add(string key, object? value) => Mutate(false, bucket => bucket.Add(key, value));

    public IContextRepository AddHidden(string key, object? value) => Mutate(true, bucket => bucket.Add(key, value));

    public IContextRepository Add(IEnumerable<KeyValuePair<string, object?>> values) =>
        Mutate(false, bucket => bucket.AddRange(values));

    public IContextRepository AddHidden(IEnumerable<KeyValuePair<string, object?>> values) =>
        Mutate(true, bucket => bucket.AddRange(values));

    public IContextRepository AddIf(string key, object? value) => Mutate(false, bucket => bucket.AddIf(key, value));

    public IContextRepository AddHiddenIf(string key, object? value) => Mutate(true, bucket => bucket.AddIf(key, value));

    public IContextRepository Push(string key, params object?[] values) => Mutate(false, bucket => bucket.Push(key, values));

    public IContextRepository PushHidden(string key, params object?[] values) => Mutate(true, bucket => bucket.Push(key, values));

    public object? Pop(string key) => ReadKey(false, key, bucket => bucket.Pop(key), (object?)null);

    public object? PopHidden(string key) => ReadKey(true, key, bucket => bucket.Pop(key), (object?)null);

    public bool StackContains(string key, object? value) => ReadKey(false, key, bucket => bucket.StackContains(key, value), false);

    public bool HiddenStackContains(string key, object? value) => ReadKey(true, key, bucket => bucket.StackContains(key, value), false);

    public long Increment(string key, long amount = 1) => EnsureState().Data.Increment(key, amount);

    public long Decrement(string key, long amount = 1) => EnsureState().Data.Increment(key, checked(-amount));

    public object? Get(string key, object? defaultValue = null) =>
        Bucket(false) is { } data ? data.Get(key, defaultValue) : DefaultForKey(key, defaultValue);

    public object? GetHidden(string key, object? defaultValue = null) =>
        Bucket(true) is { } hidden ? hidden.Get(key, defaultValue) : DefaultForKey(key, defaultValue);

    public T Get<T>(string key, T defaultValue = default!) =>
        Bucket(false) is { } data ? data.Get(key, defaultValue) : DefaultForKey(key, defaultValue);

    public T GetHidden<T>(string key, T defaultValue = default!) =>
        Bucket(true) is { } hidden ? hidden.Get(key, defaultValue) : DefaultForKey(key, defaultValue);

    public IReadOnlyDictionary<string, object?> Only(params string[] keys) => ReadKeys(false, keys, bucket => bucket.Only(keys));

    public IReadOnlyDictionary<string, object?> OnlyHidden(params string[] keys) => ReadKeys(true, keys, bucket => bucket.Only(keys));

    public IReadOnlyDictionary<string, object?> Except(params string[] keys) => ReadKeys(false, keys, bucket => bucket.Except(keys));

    public IReadOnlyDictionary<string, object?> ExceptHidden(params string[] keys) => ReadKeys(true, keys, bucket => bucket.Except(keys));

    public object? Pull(string key, object? defaultValue = null) =>
        ReadKey(false, key, bucket => bucket.Pull(key, defaultValue), defaultValue);

    public object? PullHidden(string key, object? defaultValue = null) =>
        ReadKey(true, key, bucket => bucket.Pull(key, defaultValue), defaultValue);

    public bool Has(string key) => ReadKey(false, key, bucket => bucket.Has(key), false);

    public bool HasHidden(string key) => ReadKey(true, key, bucket => bucket.Has(key), false);

    public bool Missing(string key) => !Has(key);

    public bool MissingHidden(string key) => !HasHidden(key);

    public IContextRepository Forget(params string[] keys) => ForgetBucket(false, keys);

    public IContextRepository ForgetHidden(params string[] keys) => ForgetBucket(true, keys);

    public IReadOnlyDictionary<string, object?> All() => Bucket(false)?.All() ?? EmptyDictionary;

    public IReadOnlyDictionary<string, object?> AllHidden() => Bucket(true)?.All() ?? EmptyDictionary;

    public bool IsEmpty() => Bucket(false)?.IsEmpty ?? true;

    public bool IsHiddenEmpty() => Bucket(true)?.IsEmpty ?? true;

    public IContextRepository Flush()
    {
        current.Value?.Flush();
        return this;
    }

    public async Task ScopeAsync(
        Func<Task> callback,
        IReadOnlyDictionary<string, object?>? data = null,
        IReadOnlyDictionary<string, object?>? hidden = null)
    {
        ArgumentNullException.ThrowIfNull(callback);
        await ScopeAsync(async () =>
        {
            await callback().ConfigureAwait(false);
            return true;
        }, data, hidden).ConfigureAwait(false);
    }

    public async Task<T> ScopeAsync<T>(
        Func<Task<T>> callback,
        IReadOnlyDictionary<string, object?>? data = null,
        IReadOnlyDictionary<string, object?>? hidden = null)
    {
        ArgumentNullException.ThrowIfNull(callback);
        using var activity = ContextTelemetry.StartScope("scope");
        var previous = current.Value;
        var scoped = previous?.Clone() ?? new ContextState();
        if (data is not null)
            scoped.Data.AddRange(data);
        if (hidden is not null)
            scoped.Hidden.AddRange(hidden);
        current.Value = scoped;
        try
        {
            return await callback().ConfigureAwait(false);
        }
        finally
        {
            current.Value = previous;
        }
    }

    public IContextRepository When(
        bool condition,
        Action<IContextRepository> onTrue,
        Action<IContextRepository>? onFalse = null)
    {
        ArgumentNullException.ThrowIfNull(onTrue);
        if (condition)
            onTrue(this);
        else
            onFalse?.Invoke(this);
        return this;
    }

    public IContextRepository Dehydrating(Action<IContextRepository> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (hooksGate)
            dehydratingHooks.Add(callback);
        return this;
    }

    public IContextRepository Hydrated(Action<IContextRepository> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (hooksGate)
            hydratedHooks.Add(callback);
        return this;
    }

    public ContextSnapshot Dehydrate()
    {
        var state = current.Value;
        var hooks = SnapshotHooks(dehydratingHooks);
        if (hooks.Length == 0 && (state is null || state.IsCompletelyEmpty))
            return ContextSnapshot.Empty;

        var working = state?.Clone() ?? new ContextState();
        if (hooks.Length > 0)
        {
            var previous = current.Value;
            current.Value = working;
            try
            {
                foreach (var hook in hooks)
                    hook(this);
            }
            finally
            {
                current.Value = previous;
            }
        }

        if (working.IsCompletelyEmpty)
            return ContextSnapshot.Empty;

        var snapshot = new ContextSnapshot
        {
            Data = working.Data.ToJsonDictionary(),
            Hidden = working.Hidden.ToJsonDictionary(),
        };
        ContextTelemetry.RecordDehydrate(snapshot.Data.Count, snapshot.Hidden.Count);
        return snapshot;
    }

    public void Hydrate(ContextSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            current.Value?.Flush();
            return;
        }

        var state = EnsureState();
        state.Data.ReplaceFromJson(snapshot.Data);
        state.Hidden.ReplaceFromJson(snapshot.Hidden);
        ContextTelemetry.RecordHydrate(snapshot.Data.Count, snapshot.Hidden.Count);

        foreach (var hook in SnapshotHooks(hydratedHooks))
            hook(this);
    }

    private ContextBucket? Bucket(bool hidden) =>
        current.Value is { } state ? (hidden ? state.Hidden : state.Data) : null;

    private ContextRepository Mutate(bool hidden, Action<ContextBucket> action)
    {
        var state = EnsureState();
        action(hidden ? state.Hidden : state.Data);
        return this;
    }

    private static TResult DefaultForKey<TResult>(string key, TResult fallback)
    {
        _ = ContextValues.ValidateKey(key);
        return fallback;
    }

    private TResult ReadKey<TResult>(bool hidden, string key, Func<ContextBucket, TResult> read, TResult fallback) =>
        Bucket(hidden) is { } bucket ? read(bucket) : DefaultForKey(key, fallback);

    private IReadOnlyDictionary<string, object?> ReadKeys(
        bool hidden,
        string[] keys,
        Func<ContextBucket, IReadOnlyDictionary<string, object?>> read)
    {
        if (Bucket(hidden) is { } bucket)
            return read(bucket);
        ValidateKeys(keys);
        return EmptyDictionary;
    }

    private ContextRepository ForgetBucket(bool hidden, string[] keys)
    {
        if (Bucket(hidden) is { } bucket)
            bucket.Forget(keys);
        else
            ValidateKeys(keys);
        return this;
    }

    private ContextState EnsureState()
    {
        var state = current.Value;
        if (state is null)
        {
            state = new ContextState();
            current.Value = state;
        }
        return state;
    }

    private Action<IContextRepository>[] SnapshotHooks(List<Action<IContextRepository>> hooks)
    {
        lock (hooksGate)
            return hooks.Count == 0 ? [] : [.. hooks];
    }

    private static void ValidateKeys(string[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
            _ = ContextValues.ValidateKey(key);
    }
}
