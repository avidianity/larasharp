namespace Larasharp.Framework.Configuration;

/// <summary>
/// Lists the drivers of the first-party packages for the error "needs the package".
/// It is the only place outside the driver packages that holds their names, and no code branches on it.
/// </summary>
internal static class DriverPackages
{
    private static readonly DriverPackage[] Known =
    [
        new("HASH_DRIVER", "argon", "Larasharp.Hashing.Argon2"),
        new("HASH_DRIVER", "argon2i", "Larasharp.Hashing.Argon2"),
        new("HASH_DRIVER", "argon2id", "Larasharp.Hashing.Argon2"),
        new("HASH_DRIVER", "bcrypt", "Larasharp.Hashing.Bcrypt"),
    ];

    internal static DriverPackage? Find(string setting, string name) =>
        Array.Find(Known, driver => driver.Setting == setting && driver.Name == name);
}
