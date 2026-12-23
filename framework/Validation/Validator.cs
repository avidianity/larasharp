using FluentValidation;
using Larasharp.Framework.Validation.Contracts;
using System.Diagnostics.CodeAnalysis;
using FvValidationResult = FluentValidation.Results.ValidationResult;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Laravel 13 Form Request validator base that hides FluentValidation types behind explicit interface implementations.
/// </summary>
public abstract class Validator<T> : IValidator<T>, IValidationLifecycle
    where T : notnull
{
    private static readonly IReadOnlyDictionary<string, string> EmptyMap =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private readonly Lazy<CompiledValidator<T>> compiled;

    protected Validator()
    {
        compiled = new Lazy<CompiledValidator<T>>(BuildCompiled, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>When true, stops validating all remaining rules and properties after the first failure.</summary>
    protected bool StopOnFirstFailure { get; set; }

    /// <summary>Message returned with HTTP 403 when <see cref="AuthorizeAsync"/> returns false.</summary>
    protected virtual string AuthorizationFailureMessage => "This action is unauthorized.";

    string IValidationLifecycle.AuthorizationFailureMessage => AuthorizationFailureMessage;

    bool IValidationLifecycle.StopOnFirstFailure => StopOnFirstFailure;

    private CompiledValidator<T> Compiled => compiled.Value;

    /// <summary>Determines whether the caller is authorized to submit this request (runs before validation).</summary>
    protected virtual ValueTask<bool> AuthorizeAsync(T input, HttpContext? httpContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(true);

    /// <summary>Prepares or normalizes request state before validation rules execute.</summary>
    protected virtual ValueTask PrepareForValidationAsync(T input, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <summary>Declares validation rules for <typeparamref name="T"/>.</summary>
    protected abstract void Rules(RuleBuilder<T> rules);

    /// <summary>Custom error messages keyed by <c>"field.rule"</c> or <c>"rule"</c>.</summary>
    protected virtual IReadOnlyDictionary<string, string> Messages() => EmptyMap;

    /// <summary>Custom human-readable attribute names keyed by snake_case field name.</summary>
    protected virtual IReadOnlyDictionary<string, string> Attributes() => EmptyMap;

    /// <summary>Runs after standard rules so custom cross-field checks can append errors to <paramref name="errors"/>.</summary>
    protected virtual ValueTask AfterAsync(T input, ValidationErrors errors, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <summary>Runs only after authorization, rules, and <see cref="AfterAsync"/> succeed with zero errors.</summary>
    protected virtual ValueTask PassedValidationAsync(T input, HttpContext? httpContext, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    [SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "Intentionally hides FluentValidation API from consumer Validator<T> subclasses.")]
    FvValidationResult IValidator<T>.Validate(T instance) => Compiled.Validate(instance);

    [SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "Intentionally hides FluentValidation API from consumer Validator<T> subclasses.")]
    Task<FvValidationResult> IValidator<T>.ValidateAsync(T instance, CancellationToken cancellation) =>
        Compiled.ValidateAsync(instance, cancellation);

    [SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "Intentionally hides FluentValidation API from consumer Validator<T> subclasses.")]
    FvValidationResult IValidator.Validate(IValidationContext context) => ((IValidator)Compiled).Validate(context);

    [SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "Intentionally hides FluentValidation API from consumer Validator<T> subclasses.")]
    Task<FvValidationResult> IValidator.ValidateAsync(IValidationContext context, CancellationToken cancellation) =>
        ((IValidator)Compiled).ValidateAsync(context, cancellation);

    [SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "Intentionally hides FluentValidation API from consumer Validator<T> subclasses.")]
    IValidatorDescriptor IValidator.CreateDescriptor() => Compiled.CreateDescriptor();

    [SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "Intentionally hides FluentValidation API from consumer Validator<T> subclasses.")]
    bool IValidator.CanValidateInstancesOfType(Type type) => ((IValidator)Compiled).CanValidateInstancesOfType(type);

    ValueTask<bool> IValidationLifecycle.AuthorizeAsync(object value, HttpContext? httpContext, CancellationToken cancellationToken) =>
        AuthorizeAsync((T)value, httpContext, cancellationToken);

    ValueTask IValidationLifecycle.PrepareAsync(object value, CancellationToken cancellationToken) =>
        PrepareForValidationAsync((T)value, cancellationToken);

    ValueTask IValidationLifecycle.AfterAsync(object value, ValidationErrors errors, CancellationToken cancellationToken) =>
        AfterAsync((T)value, errors, cancellationToken);

    ValueTask IValidationLifecycle.PassedValidationAsync(object value, HttpContext? httpContext, CancellationToken cancellationToken) =>
        PassedValidationAsync((T)value, httpContext, cancellationToken);

    private CompiledValidator<T> BuildCompiled()
    {
        var builder = new RuleBuilder<T>();
        Rules(builder);
        return new CompiledValidator<T>(builder, StopOnFirstFailure, Messages(), Attributes());
    }
}
