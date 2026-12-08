namespace SupplierSelectionDSS.Models;

public class AHPTemplateBatchOptionViewModel
{
    public int BatchId { get; set; }
    public string BatchCode { get; set; } = string.Empty;
    public string BatchName { get; set; } = string.Empty;
    public string GroupName { get; set; } = string.Empty;
    public double CRValue { get; set; }
    public int MatchingPairCount { get; set; }
    public int TotalPairCount { get; set; }
}
