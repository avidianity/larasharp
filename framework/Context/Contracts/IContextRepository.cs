using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Context.Contracts;

/// <summary>Execution-scoped repository storing visible and hidden contextual data per async flow.</summary>
[SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches context repository method names (Get, When).")]
public interface IContextRepository
{
    /// <summary>Adds or replaces a visible context entry.</summary>
    IContextRepository Add(string key, object? value);

    /// <summary>Adds or replaces a hidden context entry that is never logged automatically.</summary>
    IContextRepository AddHidden(string key, object? value);

    /// <summary>Adds or replaces multiple visible context entries.</summary>
    IContextRepository Add(IEnumerable<KeyValuePair<string, object?>> values);

    /// <summary>Adds or replaces multiple hidden context entries.</summary>
    IContextRepository AddHidden(IEnumerable<KeyValuePair<string, object?>> values);

    /// <summary>Adds a visible context entry only when <paramref name="key"/> is not already present.</summary>
    IContextRepository AddIf(string key, object? value);

    /// <summary>Adds a hidden context entry only when <paramref name="key"/> is not already present.</summary>
    IContextRepository AddHiddenIf(string key, object? value);

    /// <summary>Pushes one or more values onto the visible stack stored at <paramref name="key"/>.</summary>
    IContextRepository Push(string key, params object?[] values);

    /// <summary>Pushes one or more values onto the hidden stack stored at <paramref name="key"/>.</summary>
    IContextRepository PushHidden(string key, params object?[] values);

    /// <summary>Removes and returns the most recently pushed value from the visible stack at <paramref name="key"/>.</summary>
    object? Pop(string key);

    /// <summary>Removes and returns the most recently pushed value from the hidden stack at <paramref name="key"/>.</summary>
    object? PopHidden(string key);

    /// <summary>Determines whether the visible stack at <paramref name="key"/> contains <paramref name="value"/>.</summary>
    bool StackContains(string key, object? value);

    /// <summary>Determines whether the hidden stack at <paramref name="key"/> contains <paramref name="value"/>.</summary>
    bool HiddenStackContains(string key, object? value);

    /// <summary>Increments a numeric visible context entry by <paramref name="amount"/> and returns the updated value.</summary>
    long Increment(string key, long amount = 1);

    /// <summary>Decrements a numeric visible context entry by <paramref name="amount"/> and returns the updated value.</summary>
    long Decrement(string key, long amount = 1);

    /// <summary>Returns the visible context value for <paramref name="key"/>, or <paramref name="defaultValue"/> when missing.</summary>
    object? Get(string key, object? defaultValue = null);

    /// <summary>Returns the hidden context value for <paramref name="key"/>, or <paramref name="defaultValue"/> when missing.</summary>
    object? GetHidden(string key, object? defaultValue = null);

    /// <summary>Returns the visible context value for <paramref name="key"/> converted to <typeparamref name="T"/>, or <paramref name="defaultValue"/> when missing or incompatible.</summary>
    T Get<T>(string key, T defaultValue = default!);

    /// <summary>Returns the hidden context value for <paramref name="key"/> converted to <typeparamref name="T"/>, or <paramref name="defaultValue"/> when missing or incompatible.</summary>
    T GetHidden<T>(string key, T defaultValue = default!);

    /// <summary>Returns a snapshot containing only the specified visible context keys that exist.</summary>
    IReadOnlyDictionary<string, object?> Only(params string[] keys);

    /// <summary>Returns a snapshot containing only the specified hidden context keys that exist.</summary>
    IReadOnlyDictionary<string, object?> OnlyHidden(params string[] keys);

    /// <summary>Returns a snapshot containing all visible context entries except the specified keys.</summary>
    IReadOnlyDictionary<string, object?> Except(params string[] keys);

    /// <summary>Returns a snapshot containing all hidden context entries except the specified keys.</summary>
    IReadOnlyDictionary<string, object?> ExceptHidden(params string[] keys);

    /// <summary>Returns and removes the visible context value for <paramref name="key"/>, or returns <paramref name="defaultValue"/> when missing.</summary>
    object? Pull(string key, object? defaultValue = null);

    /// <summary>Returns and removes the hidden context value for <paramref name="key"/>, or returns <paramref name="defaultValue"/> when missing.</summary>
    object? PullHidden(string key, object? defaultValue = null);

    /// <summary>Determines whether <paramref name="key"/> exists in visible context.</summary>
    bool Has(string key);

    /// <summary>Determines whether <paramref name="key"/> exists in hidden context.</summary>
    bool HasHidden(string key);

    /// <summary>Determines whether <paramref name="key"/> does not exist in visible context.</summary>
    bool Missing(string key);

    /// <summary>Determines whether <paramref name="key"/> does not exist in hidden context.</summary>
    bool MissingHidden(string key);

    /// <summary>Removes the specified keys from visible context.</summary>
    IContextRepository Forget(params string[] keys);

    /// <summary>Removes the specified keys from hidden context.</summary>
    IContextRepository ForgetHidden(params string[] keys);

    /// <summary>Returns a defensive snapshot of all visible context entries.</summary>
    IReadOnlyDictionary<string, object?> All();

    /// <summary>Returns a defensive snapshot of all hidden context entries.</summary>
    IReadOnlyDictionary<string, object?> AllHidden();

    /// <summary>Determines whether visible context contains no entries.</summary>
    bool IsEmpty();

    /// <summary>Determines whether hidden context contains no entries.</summary>
    bool IsHiddenEmpty();

    /// <summary>Clears both visible and hidden entries in the current async execution flow.</summary>
    IContextRepository Flush();

    /// <summary>Runs <paramref name="callback"/> inside an isolated context scope and restores prior state on exit.</summary>
    Task ScopeAsync(
        Func<Task> callback,
        IReadOnlyDictionary<string, object?>? data = null,
        IReadOnlyDictionary<string, object?>? hidden = null);

    /// <summary>Runs <paramref name="callback"/> inside an isolated context scope and restores prior state on exit.</summary>
    Task<T> ScopeAsync<T>(
        Func<Task<T>> callback,
        IReadOnlyDictionary<string, object?>? data = null,
        IReadOnlyDictionary<string, object?>? hidden = null);

    /// <summary>Conditionally invokes <paramref name="onTrue"/> or <paramref name="onFalse"/> with this repository.</summary>
    IContextRepository When(
        bool condition,
        Action<IContextRepository> onTrue,
        Action<IContextRepository>? onFalse = null);

    /// <summary>Registers a callback invoked on an isolated snapshot copy before context is dehydrated.</summary>
    IContextRepository Dehydrating(Action<IContextRepository> callback);

    /// <summary>Registers a callback invoked after context is hydrated from a non-null snapshot.</summary>
    IContextRepository Hydrated(Action<IContextRepository> callback);

    /// <summary>Captures visible and hidden context into a JSON-serializable snapshot.</summary>
    ContextSnapshot Dehydrate();

    /// <summary>Restores visible and hidden context from <paramref name="snapshot"/> into the current async flow.</summary>
    void Hydrate(ContextSnapshot? snapshot);
}
