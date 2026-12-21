namespace Larasharp.Framework.Database.Contracts;

/// <summary>Expected column metadata emitted by a compile-time <see cref="ISqlRow{TSelf}"/> mapping.</summary>
public sealed record SqlColumnExpectation(string Name, Type DataType, bool AllowNull);
