namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>A collation of the checked database.</summary>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsVisible">Whether its name without a schema means this collation.</param>
/// <param name="IsDeterministic">Whether only equal bytes are equal. Without this, some operators fail for every value.</param>
internal sealed record ExistingCollation(string Schema, string Name, bool IsVisible, bool IsDeterministic) : ExistingName(Schema, Name, IsVisible);
