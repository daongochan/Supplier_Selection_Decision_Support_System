namespace SupplierSelectionDSS.Models;

public class AHPInconsistencySuggestionViewModel
{
    public int CriteriaRowId { get; set; }
    public string CriteriaRowCode { get; set; } = string.Empty;
    public string CriteriaRowName { get; set; } = string.Empty;

    public int CriteriaColId { get; set; }
    public string CriteriaColCode { get; set; } = string.Empty;
    public string CriteriaColName { get; set; } = string.Empty;

    public string CurrentCode { get; set; } = string.Empty;
    public decimal CurrentValue { get; set; }

    public double IdealRatio { get; set; }

    public string SuggestedCode { get; set; } = string.Empty;
    public decimal SuggestedValue { get; set; }

    public double DeviationFactor { get; set; }
    public double ProjectedCR { get; set; }
    public bool ProjectedIsConsistent { get; set; }

    public string Explanation { get; set; } = string.Empty;
}
