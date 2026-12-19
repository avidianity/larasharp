namespace Larasharp.Framework.Http;

/// <summary>The named limiters every application starts with, in requests per minute.</summary>
internal static class RateLimitDefaults
{
    /// <summary>The limiter for every route that names none.</summary>
    public const string Api = "api";

    /// <summary>The limiter for sign-in attempts.</summary>
    public const string SignIn = "sign-in";

    /// <summary>The limiter for file uploads.</summary>
    public const string Uploads = "uploads";

    public static Dictionary<string, int> Create() => new(StringComparer.Ordinal)
    {
        [Api] = 300,
        [SignIn] = 10,
        [Uploads] = 30,
    };
}
