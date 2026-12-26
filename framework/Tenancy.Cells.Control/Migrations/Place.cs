namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Where a statement is.</summary>
/// <param name="Migration">The index of its migration in the pending ones.</param>
/// <param name="Statement">Its number in the migration, from 1, or 0 for the migration as a whole.</param>
internal readonly record struct Place(int Migration, int Statement);
