using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation.Contracts;
using System.Buffers;
using System.Text.Json;

namespace Larasharp.Framework.Mcp.Schema;

/// <summary>Turns raw arguments into validated input. Invalid arguments throw a 422 <see cref="HttpException"/>.</summary>
internal static class McpInput
{
    public static async Task<T> BindAsync<T>(
        JsonSerializerOptions options,
        McpTypes types,
        IServiceProvider services,
        IDictionary<string, JsonElement>? arguments,
        CancellationToken cancellationToken)
        where T : class
    {
        var input = Read<T>(options, services, arguments);
        if (types.Get<T>().Properties.Count == 0)
            return input;

        // A missing validator must fail the call, never skip the rules.
        McpInputSchema.Validator<T>(services);
        var errors = await services.GetRequiredService<IRequestValidator>().ValidateAsync(input, cancellationToken).ConfigureAwait(false);
        return errors.Count == 0 ? input : throw HttpException.Validation(errors);
    }

    private static T Read<T>(JsonSerializerOptions options, IServiceProvider services, IDictionary<string, JsonElement>? arguments)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(Write(arguments), McpTypes.Get<T>(options))!;
        }
        catch (JsonException error)
        {
            throw ErrorTranslation.Json(error, services.GetRequiredService<MessageCatalog>());
        }
    }

    private static ReadOnlySpan<byte> Write(IDictionary<string, JsonElement>? arguments)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in arguments ?? new Dictionary<string, JsonElement>())
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan;
    }
}
