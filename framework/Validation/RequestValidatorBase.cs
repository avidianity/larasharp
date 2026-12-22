using FluentValidation;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Laravel-style Form Request validator base supporting authorization, input preparation,
/// stop-on-first-failure, post-rule <c>AfterAsync</c> hooks, and <c>PassedValidationAsync</c>.
/// </summary>
public abstract class RequestValidatorBase<T> : AbstractValidator<T>, IValidationLifecycle
    where T : notnull
{
    private bool stopOnFirstFailure;

    /// <summary>When true, stops validating all remaining rules and properties after the first failure.</summary>
    protected bool StopOnFirstFailure
    {
        get => stopOnFirstFailure;
        set
        {
            stopOnFirstFailure = value;
            var mode = value ? CascadeMode.Stop : CascadeMode.Continue;
            ClassLevelCascadeMode = mode;
            RuleLevelCascadeMode = mode;
        }
    }

    /// <summary>Message returned with HTTP 403 when <see cref="AuthorizeAsync"/> returns false.</summary>
    protected virtual string AuthorizationFailureMessage => "This action is unauthorized.";

    string IValidationLifecycle.AuthorizationFailureMessage => AuthorizationFailureMessage;

    bool IValidationLifecycle.StopOnFirstFailure => StopOnFirstFailure;

    /// <summary>Determines whether the caller is authorized to submit this request (runs before validation).</summary>
    protected virtual ValueTask<bool> AuthorizeAsync(T value, HttpContext? httpContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(true);

    /// <summary>Prepares or normalizes request state before validation rules execute.</summary>
    protected virtual ValueTask PrepareAsync(T value, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <summary>Runs after standard rules so custom cross-field checks can append errors to <paramref name="errors"/>.</summary>
    protected virtual ValueTask AfterAsync(T value, ValidationErrors errors, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <summary>Runs only after authorization, rules, and <see cref="AfterAsync"/> succeed with zero errors.</summary>
    protected virtual ValueTask PassedValidationAsync(T value, HttpContext? httpContext, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    ValueTask<bool> IValidationLifecycle.AuthorizeAsync(object value, HttpContext? httpContext, CancellationToken cancellationToken) =>
        AuthorizeAsync((T)value, httpContext, cancellationToken);

    ValueTask IValidationLifecycle.PrepareAsync(object value, CancellationToken cancellationToken) =>
        PrepareAsync((T)value, cancellationToken);

    ValueTask IValidationLifecycle.AfterAsync(object value, ValidationErrors errors, CancellationToken cancellationToken) =>
        AfterAsync((T)value, errors, cancellationToken);

    ValueTask IValidationLifecycle.PassedValidationAsync(object value, HttpContext? httpContext, CancellationToken cancellationToken) =>
        PassedValidationAsync((T)value, httpContext, cancellationToken);
}
