using Larasharp.Framework.Http.Exceptions;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Runs registered FluentValidation rules and <see cref="PatchField{T}"/> null checks outside MVC controllers.</summary>
public interface IRequestValidator
{
    /// <summary>Validates <paramref name="value"/> and returns field errors keyed by snake_case JSON path.</summary>
    Task<IReadOnlyDictionary<string, string[]>> ValidateAsync<T>(T value, CancellationToken cancellationToken = default)
        where T : notnull;

    /// <summary>Validates <paramref name="value"/> and throws <see cref="HttpException"/> (422) when any rule fails.</summary>
    Task ValidateOrThrowAsync<T>(T value, CancellationToken cancellationToken = default)
        where T : notnull;
}
