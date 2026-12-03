using System;
namespace CrestCreates.Domain.Shared.Permissions;

internal static class IdentityCanonicalizer
{
    public static string Canonicalize(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{label} cannot be empty.", nameof(value));
        }

        var trimmed = value.Trim();
        return Guid.TryParse(trimmed, out var guid) ? guid.ToString("D") : trimmed;
    }
}
