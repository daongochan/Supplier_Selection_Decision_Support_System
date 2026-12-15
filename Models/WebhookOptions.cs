namespace SupplierSelectionDSS.Models;

public class WebhookOptions
{
    public const string SectionName = "Webhooks";

    public bool Enabled { get; set; } = false;

    public List<string> EndpointUrls { get; set; } = new();

    public string? SigningSecret { get; set; }

    public int TimeoutSeconds { get; set; } = 8;
}
