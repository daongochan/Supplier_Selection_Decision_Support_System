namespace SupplierSelectionDSS.Models;

public class MultiInstanceOptions
{
    public const string SectionName = "MultiInstance";

    public bool Enabled { get; set; } = false;

    public bool UseDatabaseDataProtectionKeys { get; set; } = false;

    public string SharedReportsDirectory { get; set; } = string.Empty;

    public string KeyEncryptionCertificatePath { get; set; } = string.Empty;

    public string KeyEncryptionCertificatePassword { get; set; } = string.Empty;
}
