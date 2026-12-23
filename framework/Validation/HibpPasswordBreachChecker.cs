using Larasharp.Framework.Validation.Contracts;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Validation;

/// <summary>Have I Been Pwned k-anonymity range API implementation of <see cref="IPasswordBreachChecker"/>.</summary>
public sealed class HibpPasswordBreachChecker : IPasswordBreachChecker, IDisposable
{
    private static readonly Uri BaseAddress = new("https://api.pwnedpasswords.com/range/");
    private readonly HttpClient httpClient;
    private readonly bool ownsClient;

    public HibpPasswordBreachChecker()
        : this(CreateDefaultClient(), ownsClient: true)
    {
    }

    public HibpPasswordBreachChecker(HttpClient httpClient)
        : this(httpClient ?? throw new ArgumentNullException(nameof(httpClient)), ownsClient: false)
    {
    }

    private HibpPasswordBreachChecker(HttpClient httpClient, bool ownsClient)
    {
        this.httpClient = httpClient;
        this.ownsClient = ownsClient;
    }

    public async ValueTask<int> CountBreachesAsync(string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(password);
        var hex = ComputeSha1Hex(password);
        var prefix = hex[..5];
        var suffix = hex[5..];

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseAddress, prefix));
        request.Headers.TryAddWithoutValidation("Add-Padding", "true");
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return 0;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseCount(body, suffix);
        }
        catch (HttpRequestException)
        {
            return 0;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (ownsClient)
        {
            httpClient.Dispose();
        }
    }

    internal static int ParseCount(string body, string suffix)
    {
        foreach (var rawLine in body.Split('\n'))
        {
            var line = rawLine.Trim();
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || colon == line.Length - 1) continue;
            if (!line.AsSpan(0, colon).Equals(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            if (int.TryParse(line.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                return count;
            }
        }

        return 0;
    }

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "Have I Been Pwned k-anonymity range API protocol mandates SHA-1 prefixes.")]
    private static string ComputeSha1Hex(string password) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "HttpClient disposes the owned SocketsHttpHandler via disposeHandler: true.")]
    private static HttpClient CreateDefaultClient() =>
        new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
}
