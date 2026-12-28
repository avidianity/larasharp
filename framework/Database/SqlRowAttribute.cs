using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>Generates a reflection-free <see cref="ISqlRow{TSelf}"/> implementation at compile time.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class SqlRowAttribute : Attribute;
