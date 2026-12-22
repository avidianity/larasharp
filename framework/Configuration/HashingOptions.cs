namespace Larasharp.Framework.Configuration;

/// <summary>Password hashing driver and algorithm settings.</summary>
public sealed record HashingOptions(string Driver = "bcrypt")
{
    public BcryptOptions Bcrypt { get; init; } = new();
    public ArgonOptions Argon { get; init; } = new();
}
