namespace SupplierSelectionDSS.Models;

public class EvaluationImportCellItem
{
    public int SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;
    public int CriteriaId { get; set; }
    public string CriteriaCode { get; set; } = string.Empty;
    public string CriteriaName { get; set; } = string.Empty;
    public string RawText { get; set; } = string.Empty;
    public decimal? ParsedValue { get; set; }
    public decimal? ExistingValue { get; set; }
    public bool IsChanged { get; set; }
    public bool IsValid { get; set; }
    public string? ErrorMessage { get; set; }
}

public class EvaluationOutlierWarning
{
    public int SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public int CriteriaId { get; set; }
    public string CriteriaCode { get; set; } = string.Empty;
    public string CriteriaName { get; set; } = string.Empty;
    public decimal Value { get; set; }
    public decimal ColumnMedian { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class EvaluationImportPreviewResult
{
    public int BatchId { get; set; }
    public string BatchCode { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public int MatchedSupplierCount { get; set; }
    public int MatchedCriteriaCount { get; set; }
    public int ValidCellCount { get; set; }
    public int ChangedCellCount { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public List<string> GlobalErrors { get; set; } = new();
    public List<EvaluationImportCellItem> Cells { get; set; } = new();
    public List<EvaluationOutlierWarning> Warnings { get; set; } = new();
}
