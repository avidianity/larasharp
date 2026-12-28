using System.Text.Json.Serialization;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>Supplies metadata for HTTP errors when the runtime cannot discover it through reflection.</summary>
[JsonSerializable(typeof(ErrorBody))]
internal sealed partial class ErrorJson : JsonSerializerContext;
