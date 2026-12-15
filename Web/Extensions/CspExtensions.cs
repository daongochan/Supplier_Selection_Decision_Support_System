using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

namespace SupplierSelectionDSS.Web.Extensions;

public static class CspExtensions
{
    private const string NonceItemKey = "DssCspNonce";

    public static string GetOrCreateCspNonce(this HttpContext context)
    {
        if (context.Items.TryGetValue(NonceItemKey, out var existing) &&
            existing is string nonce &&
            !string.IsNullOrEmpty(nonce))
        {
            return nonce;
        }

        var generated = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        context.Items[NonceItemKey] = generated;
        return generated;
    }

    public static string GetCspNonce(this HttpContext? context)
    {
        if (context == null)
        {
            return string.Empty;
        }

        return context.GetOrCreateCspNonce();
    }
}
