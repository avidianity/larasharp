using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Names the tenant when its database does not exist, because the error of the driver knows only the database.</summary>
internal static class LostDatabase
{
    /// <summary>Checks the name too, because the work of a transaction can fail on another database or file.</summary>
    internal static bool IsCause(Exception error, Tenant tenant) => error switch
    {
        PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName } missing => missing.MessageText.Contains(tenant.DatabaseName, StringComparison.Ordinal),
        FileNotFoundException missing => missing.Message.Contains($"'{tenant.DatabaseName}.sqlite'", StringComparison.Ordinal),
        _ => false,
    };

    internal static TenancyException Describe(Exception error, Tenant tenant) =>
        new($"Database '{tenant.DatabaseName}' of tenant '{tenant.Code}' does not exist. Restore it from a backup.", error);

    internal static async Task<T> NameAsync<T>(Task<T> work, Tenant tenant)
    {
        try
        {
            return await work.ConfigureAwait(false);
        }
        catch (Exception error) when (IsCause(error, tenant))
        {
            throw Describe(error, tenant);
        }
    }
}
