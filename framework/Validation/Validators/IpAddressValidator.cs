using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using System.Net;
using System.Net.Sockets;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a string is not a valid IPv4 or IPv6 address.</summary>
internal sealed class IpAddressValidator<T>(AddressFamily? requiredFamily, bool skipEmpty = false) : PropertyValidator<T, string?>, IFormatValidator
{
    public override string Name => requiredFamily switch
    {
        AddressFamily.InterNetwork => "Ipv4Validator",
        AddressFamily.InterNetworkV6 => "Ipv6Validator",
        _ => "IpAddressValidator",
    };

    public string Format => requiredFamily switch
    {
        AddressFamily.InterNetwork => "ipv4",
        AddressFamily.InterNetworkV6 => "ipv6",
        _ => string.Empty,
    };

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0))
        {
            return true;
        }

        if (value.Length == 0 || value.Contains('%', StringComparison.Ordinal) || !IPAddress.TryParse(value, out var parsed))
        {
            return false;
        }

        if (requiredFamily is { } family && parsed.AddressFamily != family)
        {
            return false;
        }

        return parsed.AddressFamily != AddressFamily.InterNetwork || CountDots(value) == 3;
    }

    private static int CountDots(string value)
    {
        var dots = 0;
        foreach (var ch in value)
        {
            if (ch == '.')
            {
                dots++;
            }
        }

        return dots;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
