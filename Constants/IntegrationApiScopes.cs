using System.Security.Cryptography;
using System.Text;

namespace SupplierSelectionDSS.Constants;

public static class IntegrationApiScopes
{
    public const string BatchesRead = "batches:read";
    public const string DecisionsRead = "decisions:read";
    public const string SuppliersScorecard = "suppliers:scorecard";

    public static string ComputeApiKeyHashHex(string rawApiKey)
    {
        if (string.IsNullOrWhiteSpace(rawApiKey))
        {
            throw new ArgumentException("API key cannot be empty.", nameof(rawApiKey));
        }

        var bytes = Encoding.UTF8.GetBytes(rawApiKey.Trim());
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    public static bool HasRequiredScope(string? allowedScopes, string requiredScope)
    {
        if (string.IsNullOrWhiteSpace(allowedScopes) || string.IsNullOrWhiteSpace(requiredScope))
        {
            return false;
        }

        var tokens = allowedScopes.Split(
            new[] { ',', ';', ' ' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return tokens.Any(scope =>
            string.Equals(scope, "*", StringComparison.Ordinal) ||
            string.Equals(scope, requiredScope, StringComparison.OrdinalIgnoreCase));
    }
}
