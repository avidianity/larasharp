namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>To whom a database belongs, as its own content says.</summary>
internal enum TenantMark
{
    /// <summary>The database is empty.</summary>
    None,

    /// <summary>It has the mark of the tenant.</summary>
    Own,

    /// <summary>It has other data, the mark of another tenant, or a mark that nobody can read safely.</summary>
    Foreign,
}
