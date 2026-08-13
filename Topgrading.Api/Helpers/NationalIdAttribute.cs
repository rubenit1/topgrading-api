using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.Helpers;

public static class NationalIdValidator
{
    private static readonly int[] MunicipalitiesPerDepartment =
    [
        17, 8, 16, 16, 13, 14, 19, 8, 24, 21, 9, 30, 32, 21, 8, 17, 14, 5, 11, 11, 7, 17
    ];

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var digits = value.Trim();
        if (digits.Length != 13 || !digits.All(char.IsAsciiDigit)) return false;

        if (!int.TryParse(digits.AsSpan(8, 1), out var checkDigit) ||
            !int.TryParse(digits.AsSpan(9, 2), out var department) ||
            !int.TryParse(digits.AsSpan(11, 2), out var municipality))
            return false;

        if (department < 1 || department > MunicipalitiesPerDepartment.Length) return false;
        if (municipality < 1 || municipality > MunicipalitiesPerDepartment[department - 1]) return false;

        var sum = 0;
        for (var i = 0; i < 8; i++)
        {
            sum += (digits[i] - '0') * (i + 2);
        }

        return (sum % 11) == checkDigit;
    }
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class NationalIdAttribute : ValidationAttribute
{
    public override bool IsValid(object? value)
    {
        if (value is null) return true; // Let [Required] handle null check
        return value is string s && NationalIdValidator.IsValid(s);
    }

    public override string FormatErrorMessage(string name)
        => "The DPI is invalid.";
}
