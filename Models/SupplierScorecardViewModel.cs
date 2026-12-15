namespace SupplierSelectionDSS.Models;

public class SupplierScorecardViewModel
{
    public int SupplierId { get; set; }

    public string SupplierCode { get; set; } = string.Empty;

    public string SupplierName { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string? BusinessField { get; set; }

    public string? ContactPerson { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? Address { get; set; }

    public string? TaxCode { get; set; }

    public string? Website { get; set; }

    public string? PaymentTerms { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public List<string> ProductGroups { get; set; } = new();

    public int TotalBatchesParticipated { get; set; }

    public int RankedBatchCount { get; set; }

    public int ApprovedWinsCount { get; set; }

    public double WinRatePercent { get; set; }

    public decimal? AverageRank { get; set; }

    public decimal? AverageCloseness { get; set; }

    public decimal? LatestCloseness { get; set; }

    public decimal? ClosenessDelta { get; set; }

    public string TrendDirection { get; set; } = "InsufficientData";

    public List<SupplierScorecardTrendPoint> TrendPoints { get; set; } = new();

    public List<SupplierCriterionBenchmark> CriterionBenchmarks { get; set; } = new();

    public List<SupplierBatchHistoryItem> BatchHistory { get; set; } = new();

    public int RiskScore { get; set; }

    public string RiskBand { get; set; } = "Unrated (New)";

    public bool IsReferenceIndicatorOnly { get; set; } = true;

    public string MethodologyDisclaimer { get; set; } =
        "Reference indicator only (heuristic OLS/trend index on internal batch data); not a validated probability of contract default. Final supplier awards require human governance review.";

    public decimal? OlsTrendSlope { get; set; }

    public decimal? PredictedNextCloseness { get; set; }

    public decimal? ClosenessStdDev { get; set; }

    public List<string> RiskDrivers { get; set; } = new();

    public List<string> StrengthHighlights { get; set; } = new();

    public bool PostContractSchemaAvailable { get; set; } = true;

    public int PostContractReviewCount { get; set; }

    public int UnverifiedPostContractReviewCount { get; set; }

    public decimal? AveragePostContractKpi { get; set; }

    public decimal? AverageOnTimeDeliveryRate { get; set; }

    public decimal? AverageQualityAcceptanceRate { get; set; }

    public decimal? AveragePriceComplianceRate { get; set; }

    public List<PostContractReviewItemViewModel> PostContractReviews { get; set; } = new();
}

public class SupplierScorecardTrendPoint
{
    public int BatchId { get; set; }

    public string BatchCode { get; set; } = string.Empty;

    public string BatchName { get; set; } = string.Empty;

    public DateTime RecordedAt { get; set; }

    public int RankNo { get; set; }

    public int TotalCompetitors { get; set; }

    public decimal ClosenessCoefficient { get; set; }

    public bool IsWinner { get; set; }
}

public class SupplierCriterionBenchmark
{
    public int CriteriaId { get; set; }

    public string CriteriaCode { get; set; } = string.Empty;

    public string CriteriaName { get; set; } = string.Empty;

    public string CriteriaType { get; set; } = string.Empty;

    public string? Unit { get; set; }

    public int BatchObservations { get; set; }

    public decimal SupplierAverageScore { get; set; }

    public decimal PeerAverageScore { get; set; }

    public double NormalizedPerformancePercent { get; set; }

    public double DeltaVsPeerPercent { get; set; }

    public string Standing { get; set; } = "On Par";
}

public class SupplierBatchHistoryItem
{
    public int BatchId { get; set; }

    public string BatchCode { get; set; } = string.Empty;

    public string BatchName { get; set; } = string.Empty;

    public string ProductGroupName { get; set; } = string.Empty;

    public string BatchStatus { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    public int TotalSuppliersInBatch { get; set; }

    public int? RankNo { get; set; }

    public decimal? ClosenessCoefficient { get; set; }

    public bool IsFinalWinner { get; set; }

    public string OutcomeLabel { get; set; } = string.Empty;
}
