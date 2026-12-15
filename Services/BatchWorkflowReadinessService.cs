using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class BatchWorkflowReadiness
{
    public int BatchId { get; set; }
    public string BatchCode { get; set; } = string.Empty;
    public string BatchName { get; set; } = string.Empty;
    public string BatchStatus { get; set; } = string.Empty;
    public string RowVersion { get; set; } = string.Empty;

    public int SupplierCount { get; set; }
    public int CriteriaCount { get; set; }

    public int ExpectedScoreCount { get; set; }
    public int ActualScoreCount { get; set; }
    public bool IsSetupComplete { get; set; }
    public bool IsScoresComplete { get; set; }

    public int ExpectedPairwiseCount { get; set; }
    public int ActualPairwiseCount { get; set; }
    public string AhpMode { get; set; } = DecisionLineageHelper.ModeSingle;
    public bool HasAhpResult { get; set; }
    public bool HasCompleteAhpWeights { get; set; }
    public bool IsAhpConsistent { get; set; }
    public bool IsAhpLineageValid { get; set; }
    public decimal? AhpCrValue { get; set; }
    public bool IsAhpReady => HasAhpResult && HasCompleteAhpWeights && IsAhpConsistent && IsAhpLineageValid;

    public int TopsisResultCount { get; set; }
    public bool HasValidTopsisRanks { get; set; }
    public bool IsTopsisLineageValid { get; set; }
    public string? StaleReason { get; set; }

    public bool IsTopsisComplete =>
        IsScoresComplete
        && IsAhpReady
        && SupplierCount >= 2
        && TopsisResultCount == SupplierCount
        && HasValidTopsisRanks
        && IsTopsisLineageValid;

    public bool IsCompleted { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsEvaluating { get; set; }
    public bool IsDraft { get; set; }

    public string? LatestDecisionStatus { get; set; }
    public bool HasFinalApproval { get; set; }
    public bool HasValidFinalSnapshot { get; set; }
    public bool NeedsReconciliation { get; set; }
    public bool CanGenerateReport => IsCompleted && HasFinalApproval && HasValidFinalSnapshot;

    public int CurrentStepNumber { get; set; }
    public string CurrentStepKey { get; set; } = string.Empty;
    public string CurrentStepTitle { get; set; } = string.Empty;
    public string CurrentStepDescription { get; set; } = string.Empty;
}

public class BatchWorkflowReadinessService
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ApplicationDbContext _context;

    public BatchWorkflowReadinessService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<BatchWorkflowReadiness?> GetReadinessAsync(int batchId)
    {
        var batch = await _context.EvaluationBatches
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.Suppliers)
            .Include(x => x.Criteria)
            .Include(x => x.EvaluationScores)
            .Include(x => x.AhppairwiseComparisons)
            .Include(x => x.AhpevaluatorAssignments)
            .Include(x => x.AhpevaluatorComparisons)
            .Include(x => x.Ahpresult)
            .Include(x => x.AhpcriteriaWeights)
            .Include(x => x.TopsisResults)
            .Include(x => x.Approvals)
            .Include(x => x.BatchRoundSnapshots)
            .FirstOrDefaultAsync(x => x.BatchId == batchId);

        if (batch == null)
        {
            return null;
        }

        return ComputeFromBatchEntity(batch);
    }

    public static BatchWorkflowReadiness ComputeFromBatchEntity(EvaluationBatch batch)
    {
        var supplierIds = batch.Suppliers.Select(s => s.SupplierId).ToHashSet();
        var criteriaIds = batch.Criteria.Select(c => c.CriteriaId).ToHashSet();

        var supplierCount = supplierIds.Count;
        var criteriaCount = criteriaIds.Count;
        var expectedScores = supplierCount * criteriaCount;

        var validScoresCount = batch.EvaluationScores
            .Where(s => supplierIds.Contains(s.SupplierId) && criteriaIds.Contains(s.CriteriaId))
            .Select(s => (s.SupplierId, s.CriteriaId))
            .Distinct()
            .Count();

        var isSetupComplete = supplierCount >= 2 && criteriaCount >= 2;
        var isScoresComplete = isSetupComplete && expectedScores > 0 && validScoresCount == expectedScores;

        var expectedPairs = criteriaCount >= 2 ? criteriaCount * (criteriaCount - 1) / 2 : 0;
        var actualPairs = batch.AhppairwiseComparisons
            .Count(c => criteriaIds.Contains(c.CriteriaRowId) && criteriaIds.Contains(c.CriteriaColId) && c.CriteriaRowId != c.CriteriaColId);

        var lineage = DecisionLineageHelper.EvaluateBatch(batch);

        var validTopsis = batch.TopsisResults
            .Where(r => supplierIds.Contains(r.SupplierId))
            .ToList();
        var topsisCount = validTopsis.Select(r => r.SupplierId).Distinct().Count();
        var hasValidRanks = validTopsis.Count == supplierCount && validTopsis.All(r => r.RankNo > 0);

        var finalApproval = batch.Approvals
            .Where(a => a.IsFinal && string.Equals(a.Status, ApprovalStatus.Approved, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.ApprovalDate)
            .ThenByDescending(a => a.ApprovalId)
            .FirstOrDefault();

        var latestApproval = batch.Approvals
            .OrderByDescending(a => a.ApprovalDate)
            .ThenByDescending(a => a.ApprovalId)
            .FirstOrDefault();

        var isCancelled = string.Equals(batch.Status, BatchStatus.Cancelled, StringComparison.OrdinalIgnoreCase);
        var isCompleted = string.Equals(batch.Status, BatchStatus.Completed, StringComparison.OrdinalIgnoreCase) || finalApproval != null;
        var isDraft = string.Equals(batch.Status, BatchStatus.Draft, StringComparison.OrdinalIgnoreCase);
        var isEvaluating = string.Equals(batch.Status, BatchStatus.Evaluating, StringComparison.OrdinalIgnoreCase);

        var hasValidFinalSnapshot = false;
        if (isCompleted && finalApproval != null)
        {
            var finalSnap = (batch.BatchRoundSnapshots ?? Array.Empty<BatchRoundSnapshot>())
                .Where(s => string.Equals(s.SnapshotType, "FinalApproval", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.CreatedAt)
                .ThenByDescending(s => s.SnapshotId)
                .FirstOrDefault();

            if (finalSnap != null && !string.IsNullOrWhiteSpace(finalSnap.SnapshotData))
            {
                try
                {
                    var payload = JsonSerializer.Deserialize<BatchSnapshotPayload>(finalSnap.SnapshotData, SnapshotJsonOptions);
                    hasValidFinalSnapshot = IsSnapshotPayloadComplete(payload, finalApproval);
                }
                catch
                {
                    hasValidFinalSnapshot = false;
                }
            }
        }

        var hasFinalApproval = finalApproval != null;
        var needsReconciliation = isCompleted && (!hasFinalApproval || !hasValidFinalSnapshot);

        var readiness = new BatchWorkflowReadiness
        {
            BatchId = batch.BatchId,
            BatchCode = batch.BatchCode,
            BatchName = batch.BatchName,
            BatchStatus = batch.Status,
            RowVersion = BatchConcurrencyHelper.ToBase64(batch.RowVersion),
            SupplierCount = supplierCount,
            CriteriaCount = criteriaCount,
            ExpectedScoreCount = expectedScores,
            ActualScoreCount = validScoresCount,
            IsSetupComplete = isSetupComplete,
            IsScoresComplete = isScoresComplete,
            ExpectedPairwiseCount = expectedPairs,
            ActualPairwiseCount = actualPairs,
            AhpMode = lineage.ExpectedAhpMode,
            HasAhpResult = lineage.HasAhpResult,
            HasCompleteAhpWeights = lineage.HasCompleteAhpWeights,
            IsAhpConsistent = lineage.IsAhpConsistent,
            IsAhpLineageValid = lineage.IsAhpLineageValid,
            AhpCrValue = batch.Ahpresult?.Crvalue,
            TopsisResultCount = topsisCount,
            HasValidTopsisRanks = hasValidRanks,
            IsTopsisLineageValid = lineage.IsTopsisLineageValid,
            StaleReason = lineage.StaleReason,
            IsCompleted = isCompleted,
            IsCancelled = isCancelled,
            IsEvaluating = isEvaluating,
            IsDraft = isDraft,
            LatestDecisionStatus = latestApproval?.Status,
            HasFinalApproval = hasFinalApproval,
            HasValidFinalSnapshot = hasValidFinalSnapshot,
            NeedsReconciliation = needsReconciliation
        };

        if (isCancelled)
        {
            readiness.CurrentStepNumber = 0;
            readiness.CurrentStepKey = "Cancelled";
            readiness.CurrentStepTitle = "Batch Cancelled";
            readiness.CurrentStepDescription = "This evaluation batch has been cancelled and locked.";
        }
        else if (isCompleted)
        {
            readiness.CurrentStepNumber = 5;
            readiness.CurrentStepKey = "Completed";
            readiness.CurrentStepTitle = needsReconciliation ? "Reconciliation Required" : "Evaluation Completed";
            readiness.CurrentStepDescription = needsReconciliation
                ? "Completed batch lacks a valid final approval or snapshot record and requires audit reconciliation before official reporting."
                : "Final supplier selection decision has been approved and frozen.";
        }
        else if (isDraft)
        {
            readiness.CurrentStepNumber = 1;
            readiness.CurrentStepKey = "Draft";
            readiness.CurrentStepTitle = "Ready to Start";
            readiness.CurrentStepDescription = "Scope is configured. Start the evaluation batch to unlock scoring and AHP.";
        }
        else if (!readiness.IsScoresComplete)
        {
            readiness.CurrentStepNumber = 2;
            readiness.CurrentStepKey = "Evaluation";
            readiness.CurrentStepTitle = "Complete Supplier Evaluation";
            readiness.CurrentStepDescription = $"Entered {readiness.ActualScoreCount} of {readiness.ExpectedScoreCount} required supplier-criterion scores.";
        }
        else if (!readiness.IsAhpReady)
        {
            readiness.CurrentStepNumber = 3;
            readiness.CurrentStepKey = "AHP";
            readiness.CurrentStepTitle = !readiness.IsAhpLineageValid && readiness.HasAhpResult
                ? "Recalculate AHP Weights"
                : (readiness.HasAhpResult ? "Review AHP Consistency" : "Calculate AHP Weights");
            readiness.CurrentStepDescription = !string.IsNullOrWhiteSpace(readiness.StaleReason) && readiness.HasAhpResult
                ? readiness.StaleReason!
                : (readiness.HasAhpResult
                    ? $"Current Consistency Ratio CR = {(readiness.AhpCrValue ?? 0m):0.0000}. Adjust pairwise judgments so CR <= 0.10."
                    : "Complete pairwise criteria comparisons and calculate AHP weights.");
        }
        else if (!readiness.IsTopsisComplete)
        {
            readiness.CurrentStepNumber = 4;
            readiness.CurrentStepKey = "TOPSIS";
            readiness.CurrentStepTitle = "Calculate TOPSIS Ranking";
            readiness.CurrentStepDescription = !string.IsNullOrWhiteSpace(readiness.StaleReason) && readiness.TopsisResultCount > 0
                ? readiness.StaleReason!
                : "Scores and consistent AHP weights are ready. Run TOPSIS to rank suppliers.";
        }
        else
        {
            readiness.CurrentStepNumber = 5;
            readiness.CurrentStepKey = "Decision";
            readiness.CurrentStepTitle = "Review & Approve Decision";
            readiness.CurrentStepDescription = "TOPSIS ranking is complete. Review sensitivity analysis and record the final decision.";
        }

        return readiness;
    }

    public static bool IsSnapshotPayloadComplete(BatchSnapshotPayload? payload, Approval? finalApproval)
    {
        if (payload == null)
        {
            return false;
        }

        if (payload.Suppliers.Count < 2 ||
            payload.Criteria.Count < 2 ||
            payload.EvaluationScores.Count < payload.Suppliers.Count * payload.Criteria.Count ||
            payload.AhpWeights.Count < payload.Criteria.Count ||
            payload.TopsisResults.Count < payload.Suppliers.Count)
        {
            return false;
        }

        if (payload.TopsisResults.Any(r => string.IsNullOrWhiteSpace(r.SupplierCode) || r.RankNo <= 0))
        {
            return false;
        }

        if (finalApproval?.SelectedSupplierId != null &&
            payload.SelectedSupplierId.HasValue &&
            payload.SelectedSupplierId.Value != finalApproval.SelectedSupplierId.Value)
        {
            return false;
        }

        return true;
    }
}
