namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Describes a tenant to create. A missing name or time zone keeps the stored value of an unfinished tenant.</summary>
internal sealed record NewTenant(string Code, string? Name, string? TimeZone, IReadOnlyList<string> Hostnames, bool Seed);
