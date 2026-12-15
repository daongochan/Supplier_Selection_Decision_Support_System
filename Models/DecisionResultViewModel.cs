namespace SupplierSelectionDSS.Models;

public class DecisionResultViewModel
{
    public int BatchId { get; set; }

    public string BatchCode { get; set; } = string.Empty;

    public string BatchName { get; set; } = string.Empty;

    public string BatchStatus { get; set; } = string.Empty;

    public string RowVersion { get; set; } = string.Empty;


    // =========================================================
    // TOPSIS
    // =========================================================

    public List<DecisionRankingViewModel> Ranking { get; set; }
        = new();


    public DecisionRankingViewModel? RecommendedSupplier =>
        Ranking
            .OrderBy(x => x.RankNo)
            .FirstOrDefault();


    // =========================================================
    // APPROVAL
    // =========================================================

    public bool HasApproval { get; set; }

    public int? SelectedSupplierId { get; set; }

    public string? SelectedSupplierCode { get; set; }

    public string? SelectedSupplierName { get; set; }

    public string? ApprovalStatus { get; set; }

    public string? ApprovalNotes { get; set; }

    public bool IsFinal { get; set; }

    public DateTime? ApprovalDate { get; set; }

    public string? ApprovedByName { get; set; }

    /// <summary>
    /// Kết quả phân tích độ nhạy (biến thiên trọng số +-10%, +-20%).
    /// </summary>
    public SensitivityAnalysisResultViewModel? SensitivityAnalysis { get; set; }

    public int CurrentRoundNumber { get; set; } = 1;

    public bool IsFrozenFromSnapshot { get; set; }

    public string? SnapshotMethodVersion { get; set; }

    public bool NeedsReconciliation { get; set; }

    public string? ReconciliationNotice { get; set; }

    public bool IsStaleOrIncomplete { get; set; }

    public string? StaleReason { get; set; }

    public List<DecisionHistoryItemViewModel> DecisionHistory { get; set; }
        = new();

    public List<RoundSnapshotSummaryViewModel> RoundSnapshots { get; set; }
        = new();

    public DecisionWhatIfPayloadViewModel? WhatIfData { get; set; }

    public List<DecisionComparableRoundViewModel> ComparableRounds { get; set; }
        = new();

    public McdmCrossValidationResultViewModel? CrossValidation { get; set; }

    public OrderAllocationRequest? DefaultOrderAllocation { get; set; }

    public OrderAllocationResultViewModel? InitialOrderAllocation { get; set; }

    public bool PostContractSchemaAvailable { get; set; } = true;

    public List<ContractAwardDeliveryItemViewModel> ConfirmedDeliveries { get; set; } = new();

    public List<PostContractReviewItemViewModel> PostContractReviews { get; set; } = new();
}

public class DecisionWhatIfPayloadViewModel
{
    public List<DecisionWhatIfCriterionViewModel> Criteria { get; set; } = new();
    public List<DecisionWhatIfSupplierViewModel> Suppliers { get; set; } = new();
}

public class DecisionWhatIfCriterionViewModel
{
    public int CriteriaId { get; set; }
    public string CriteriaCode { get; set; } = string.Empty;
    public string CriteriaName { get; set; } = string.Empty;
    public string CriteriaType { get; set; } = string.Empty;
    public double BaseWeight { get; set; }
}

public class DecisionWhatIfSupplierViewModel
{
    public int SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;
    public int BaselineRank { get; set; }
    public double BaselineCloseness { get; set; }
    public List<double> Scores { get; set; } = new();
}

public class DecisionComparableRoundViewModel
{
    public string RoundKey { get; set; } = string.Empty;
    public int RoundNumber { get; set; }
    public string Label { get; set; } = string.Empty;
    public string SnapshotType { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public decimal? AhpCrValue { get; set; }
    public List<DecisionRankingViewModel> Ranking { get; set; } = new();
    public List<BatchSnapshotWeightItem> Weights { get; set; } = new();
}

