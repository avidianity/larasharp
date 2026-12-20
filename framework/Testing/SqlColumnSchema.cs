namespace Larasharp.Framework.Testing;

/// <summary>Column metadata returned by <see cref="SqlSchemaVerifier"/>.</summary>
public sealed record SqlColumnSchema(string Name, Type DataType, bool AllowNull);
