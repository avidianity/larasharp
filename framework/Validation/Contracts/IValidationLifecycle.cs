namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Optional Laravel-style Form Request lifecycle hooks implemented by <see cref="RequestValidatorBase{T}"/>.</summary>
internal interface IValidationLifecycle
{
    string AuthorizationFailureMessage { get; }

    bool StopOnFirstFailure { get; }

    ValueTask<bool> AuthorizeAsync(object value, HttpContext? httpContext, CancellationToken cancellationToken);

    ValueTask PrepareAsync(object value, CancellationToken cancellationToken);

    ValueTask AfterAsync(object value, ValidationErrors errors, CancellationToken cancellationToken);

    ValueTask PassedValidationAsync(object value, HttpContext? httpContext, CancellationToken cancellationToken);
}
