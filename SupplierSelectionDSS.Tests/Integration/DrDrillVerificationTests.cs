using System;
using System.IO;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SupplierSelectionDSS.Tests.Integration;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class DrDrillFactAttribute : FactAttribute
{
    public DrDrillFactAttribute()
    {
        var mode = Environment.GetEnvironmentVariable("DSS_DR_KEYS_MODE");
        if (!string.Equals(mode, "protect", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(mode, "unprotect", StringComparison.OrdinalIgnoreCase))
        {
            Skip = "DR key-ring verification helper is invoked exclusively by tools/verify/test_dr_drill.py (DSS_DR_KEYS_MODE=protect|unprotect).";
        }
    }
}

public class DrDrillVerificationTests
{
    private const string SampleSecretPayload = "DR-DRILL-BATCH-PAYLOAD|2026-12-15|BatchCode=DR-01";
    private const string ProtectorPurpose = "SupplierSelectionDSS.DR.KeyRingVerification.v1";

    [DrDrillFact]
    [Trait("Category", "DRDrill")]
    public void DrDrillVerification_ProtectOrUnprotectWithIsolatedKeyRing()
    {
        var mode = Environment.GetEnvironmentVariable("DSS_DR_KEYS_MODE") ?? string.Empty;
        var keysDir = Environment.GetEnvironmentVariable("DSS_DR_KEYS_DIR")
            ?? throw new InvalidOperationException("DSS_DR_KEYS_DIR must be specified.");
        var cipherFile = Environment.GetEnvironmentVariable("DSS_DR_CIPHER_FILE")
            ?? throw new InvalidOperationException("DSS_DR_CIPHER_FILE must be specified.");

        Directory.CreateDirectory(keysDir);

        var services = new ServiceCollection();
        services.AddDataProtection()
            .SetApplicationName("SupplierSelectionDSS")
            .PersistKeysToFileSystem(new DirectoryInfo(keysDir));

        using var provider = services.BuildServiceProvider();
        var protector = provider.GetDataProtectionProvider().CreateProtector(ProtectorPurpose);

        if (string.Equals(mode, "protect", StringComparison.OrdinalIgnoreCase))
        {
            var cipherBytes = protector.Protect(Encoding.UTF8.GetBytes(SampleSecretPayload));
            File.WriteAllText(cipherFile, Convert.ToBase64String(cipherBytes), Encoding.UTF8);
            Directory.GetFiles(keysDir, "key-*.xml").Should().NotBeEmpty("DataProtection key ring XML must be persisted prior to backup");
        }
        else if (string.Equals(mode, "unprotect", StringComparison.OrdinalIgnoreCase))
        {
            var cipherBytes = Convert.FromBase64String(File.ReadAllText(cipherFile, Encoding.UTF8).Trim());
            var plain = Encoding.UTF8.GetString(protector.Unprotect(cipherBytes));
            plain.Should().Be(SampleSecretPayload, "restored DataProtection key ring must decrypt pre-outage protected payloads");
        }
        else
        {
            throw new InvalidOperationException($"Unsupported DSS_DR_KEYS_MODE: {mode}");
        }
    }
}
