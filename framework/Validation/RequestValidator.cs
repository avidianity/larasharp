using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation;

/// <summary>Default <see cref="IRequestValidator"/> backed by DI-registered FluentValidation validators.</summary>
internal sealed class RequestValidator(IServiceProvider services, MessageCatalog messages) : IRequestValidator
{
    public async Task<IReadOnlyDictionary<string, string[]>> ValidateAsync<T>(T value, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        var validator = services.GetService<IValidator<T>>()
            ?? throw new InvalidOperationException($"No request validator is registered for {typeof(T).Name}.");
        return await RequestValidation.ValidateValueAsync(validator, value, messages, services, cancellationToken).ConfigureAwait(false);
    }

    public async Task ValidateOrThrowAsync<T>(T value, CancellationToken cancellationToken = default)
        where T : notnull
    {
        var errors = await ValidateAsync(value, cancellationToken).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            throw HttpException.Validation(errors);
        }
    }
}
