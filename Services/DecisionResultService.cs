using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Infrastructure.Webhooks;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Constants;

namespace SupplierSelectionDSS.Services;

public class DecisionResultService
{
    private readonly ApplicationDbContext _context;
    private readonly TOPSISService _topsisService;
    private readonly McdmCrossValidationService _crossValidationService;
    private readonly OrderAllocationService _orderAllocationService;
    private readonly PostContractReviewService? _postContractReviewService;
    private readonly IWebhookDispatcher? _webhookDispatcher;
    private readonly IWebhookOutboxService? _webhookOutbox;
    private readonly ILogger<DecisionResultService> _logger;

    private static readonly System.Text.Json.JsonSerializerOptions SnapshotJsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public DecisionResultService(
        ApplicationDbContext context,
        TOPSISService topsisService,
        ILogger<DecisionResultService>? logger = null,
        McdmCrossValidationService? crossValidationService = null,
        OrderAllocationService? orderAllocationService = null,
        PostContractReviewService? postContractReviewService = null,
        IWebhookDispatcher? webhookDispatcher = null,
        IWebhookOutboxService? webhookOutbox = null)
    {
        _context = context;
        _topsisService = topsisService;
        _logger = logger ?? NullLogger<DecisionResultService>.Instance;
        _crossValidationService = crossValidationService ?? new McdmCrossValidationService(new TOPSISCalculationService());
        _orderAllocationService = orderAllocationService ?? new OrderAllocationService();
        _postContractReviewService = postContractReviewService;
        _webhookDispatcher = webhookDispatcher;
        _webhookOutbox = webhookOutbox;
    }



    // =========================================================
    // GET RESULT
    // =========================================================

    public async Task<DecisionResultViewModel?>
        GetResultAsync(
            int batchId)
    {
        var batch =
            await _context.EvaluationBatches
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
                .Include(x => x.TopsisIdealSolutions)
                .Include(x => x.Approvals)
                .Include(x => x.BatchRoundSnapshots)
                .FirstOrDefaultAsync(
                    x =>
                        x.BatchId ==
                        batchId);


        if (batch == null)
        {
            return null;
        }

        var model =
            new DecisionResultViewModel
            {
                BatchId =
                    batch.BatchId,

                BatchCode =
                    batch.BatchCode,

                BatchName =
                    batch.BatchName,

                BatchStatus =
                    batch.Status,

                RowVersion =
                    BatchConcurrencyHelper.ToBase64(batch.RowVersion)
            };

        // =====================================================
        // APPROVALS LOOKUP (NEEDED BEFORE SNAPSHOT VALIDATION)
        // =====================================================
        var allApprovalsQuery = _context.Approvals
            .AsNoTracking()
            .Where(x => x.BatchId == batchId);

        if (_context.Database.IsRelational())
        {
            allApprovalsQuery = allApprovalsQuery
                .Include(x => x.ApprovedByNavigation)
                .Include(x => x.SelectedSupplier);
        }

        var allApprovals = await allApprovalsQuery
            .OrderBy(x => x.ApprovalDate)
            .ThenBy(x => x.ApprovalId)
            .ToListAsync();

        var finalApproval = allApprovals
            .Where(a => a.IsFinal && string.Equals(a.Status, ApprovalStatus.Approved, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.ApprovalDate)
            .ThenByDescending(a => a.ApprovalId)
            .FirstOrDefault();

        // =====================================================
        // SNAPSHOTS & ROUND HISTORY
        // =====================================================
        var rawSnapshots = await _context.BatchRoundSnapshots
            .AsNoTracking()
            .Include(x => x.CreatedByNavigation)
            .Where(x => x.BatchId == batchId)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.SnapshotId)
            .ToListAsync();

        BatchSnapshotPayload? finalSnapshotPayload = null;
        var hasCorruptFinalSnapshot = false;
        var reevalCount = 0;

        foreach (var snap in rawSnapshots)
        {
            BatchSnapshotPayload? parsed = null;
            var isFinalSnap = string.Equals(snap.SnapshotType, "FinalApproval", StringComparison.OrdinalIgnoreCase);
            try
            {
                parsed = System.Text.Json.JsonSerializer.Deserialize<BatchSnapshotPayload>(
                    snap.SnapshotData,
                    SnapshotJsonOptions);
            }
            catch
            {
                if (isFinalSnap)
                {
                    hasCorruptFinalSnapshot = true;
                    finalSnapshotPayload = null;
                }
            }

            if (string.Equals(snap.SnapshotType, "Reevaluation", StringComparison.OrdinalIgnoreCase))
            {
                reevalCount++;
            }

            var roundNo = parsed?.RoundNumber > 0
                ? parsed.RoundNumber
                : (string.Equals(snap.SnapshotType, "Reevaluation", StringComparison.OrdinalIgnoreCase)
                    ? reevalCount
                    : reevalCount + 1);

            if (isFinalSnap && parsed != null)
            {
                finalSnapshotPayload = parsed;
                hasCorruptFinalSnapshot = false;
            }

            var rankingList = parsed?.TopsisResults?
                .OrderBy(r => r.RankNo)
                .Select(r => new DecisionRankingViewModel
                {
                    SupplierId = r.SupplierId,
                    SupplierCode = r.SupplierCode ?? $"SUP-{r.SupplierId}",
                    SupplierName = r.SupplierName ?? $"Supplier #{r.SupplierId}",
                    DistanceToPIS = r.DistanceToPis,
                    DistanceToNIS = r.DistanceToNis,
                    ClosenessCoefficient = r.ClosenessCoefficient,
                    RankNo = r.RankNo
                })
                .ToList() ?? new List<DecisionRankingViewModel>();

            var topEntry = rankingList.FirstOrDefault();
            model.RoundSnapshots.Add(new RoundSnapshotSummaryViewModel
            {
                SnapshotId = snap.SnapshotId,
                RoundNumber = roundNo,
                SnapshotType = snap.SnapshotType,
                CreatedAt = snap.CreatedAt,
                ActorName = parsed?.ActorName ?? snap.CreatedByNavigation?.FullName,
                Notes = parsed?.Notes,
                TopSupplierCode = topEntry?.SupplierCode,
                TopSupplierName = topEntry?.SupplierName,
                TopClosenessCoefficient = topEntry?.ClosenessCoefficient,
                SelectedSupplierCode = parsed?.SelectedSupplierCode,
                SelectedSupplierName = parsed?.SelectedSupplierName,
                AhpCrValue = parsed?.AhpResult?.Crvalue,
                MethodVersion = parsed?.MethodVersion ?? BatchSnapshotPayload.CurrentMethodVersion,
                Ranking = rankingList,
                Weights = parsed?.AhpWeights ?? new List<BatchSnapshotWeightItem>()
            });
        }

        model.RoundSnapshots = model.RoundSnapshots
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.SnapshotId)
            .ToList();

        model.CurrentRoundNumber = string.Equals(batch.Status, BatchStatus.Completed, StringComparison.OrdinalIgnoreCase)
            ? Math.Max(1, reevalCount + 1)
            : reevalCount + 1;

        // =====================================================
        // TOPSIS RANKING (USE FROZEN SNAPSHOT IF COMPLETED, CHECK LINEAGE IF EVALUATING)
        // =====================================================

        TOPSISViewModel? liveTopsisWs = null;
        var isCompletedBatch = string.Equals(batch.Status, BatchStatus.Completed, StringComparison.OrdinalIgnoreCase);
        BatchWorkflowReadiness? currentReadiness = isCompletedBatch
            ? null
            : BatchWorkflowReadinessService.ComputeFromBatchEntity(batch);

        if (isCompletedBatch)
        {
            if (finalApproval != null &&
                !hasCorruptFinalSnapshot &&
                BatchWorkflowReadinessService.IsSnapshotPayloadComplete(finalSnapshotPayload, finalApproval))
            {
                model.IsFrozenFromSnapshot = true;
                model.SnapshotMethodVersion = finalSnapshotPayload!.MethodVersion;
                model.BatchCode = string.IsNullOrWhiteSpace(finalSnapshotPayload.BatchCode) ? batch.BatchCode : finalSnapshotPayload.BatchCode;
                model.BatchName = string.IsNullOrWhiteSpace(finalSnapshotPayload.BatchName) ? batch.BatchName : finalSnapshotPayload.BatchName;

                foreach (var r in finalSnapshotPayload.TopsisResults.OrderBy(x => x.RankNo))
                {
                    model.Ranking.Add(new DecisionRankingViewModel
                    {
                        SupplierId = r.SupplierId,
                        SupplierCode = r.SupplierCode ?? string.Empty,
                        SupplierName = r.SupplierName ?? string.Empty,
                        DistanceToPIS = r.DistanceToPis,
                        DistanceToNIS = r.DistanceToNis,
                        ClosenessCoefficient = r.ClosenessCoefficient,
                        RankNo = r.RankNo
                    });
                }

                model.SensitivityAnalysis = finalSnapshotPayload.SensitivityAnalysis;
                model.WhatIfData = BuildWhatIfFromSnapshot(finalSnapshotPayload);
            }
            else
            {
                // Completed batches MUST NOT fall back to live tables when final approval or snapshot is missing/corrupt.
                model.IsFrozenFromSnapshot = false;
                model.NeedsReconciliation = true;
                model.ReconciliationNotice = hasCorruptFinalSnapshot
                    ? "Completed batch decision snapshot JSON is unreadable or corrupted. Live tables will not be substituted; audit reconciliation is required."
                    : "Completed batch lacks a valid final approval or complete immutable FinalApproval snapshot. Audit reconciliation is required before reporting.";
            }
        }
        else if (currentReadiness != null && currentReadiness.IsTopsisComplete)
        {
            liveTopsisWs = await _topsisService.GetWorkspaceAsync(batchId);
            if (liveTopsisWs != null && liveTopsisWs.Ranking.Count > 0)
            {
                foreach (var result in liveTopsisWs.Ranking.OrderBy(x => x.RankNo))
                {
                    model.Ranking.Add(new DecisionRankingViewModel
                    {
                        SupplierId = result.SupplierId,
                        SupplierCode = result.SupplierCode,
                        SupplierName = result.SupplierName,
                        DistanceToPIS = result.DistanceToPIS,
                        DistanceToNIS = result.DistanceToNIS,
                        ClosenessCoefficient = result.ClosenessCoefficient,
                        RankNo = result.RankNo
                    });
                }

                model.SensitivityAnalysis = liveTopsisWs.SensitivityAnalysis;
                model.WhatIfData = BuildWhatIfFromWorkspace(liveTopsisWs);
            }
        }
        else if (currentReadiness != null && !string.Equals(batch.Status, BatchStatus.Cancelled, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(currentReadiness.StaleReason) || currentReadiness.TopsisResultCount > 0)
            {
                model.IsStaleOrIncomplete = true;
                model.StaleReason = currentReadiness.StaleReason
                    ?? "TOPSIS ranking is out of date with current evaluation inputs or criteria weights. Recalculate AHP and TOPSIS before approval.";
            }
        }

        if (model.WhatIfData != null)
        {
            model.CrossValidation = _crossValidationService.Analyze(model.WhatIfData);
        }


        // =====================================================
        // ALL APPROVALS & IMMUTABLE DECISION HISTORY
        // =====================================================

        var latestTopsisCalculatedAt =
            await _context.TopsisResults
                .AsNoTracking()
                .Where(
                    x =>
                        x.BatchId ==
                        batchId)
                .Select(
                    x =>
                        (DateTime?)x.CalculatedAt)
                .OrderByDescending(
                    x =>
                        x)
                .FirstOrDefaultAsync();

        var latestScoreEvaluatedAt =
            await _context.EvaluationScores
                .AsNoTracking()
                .Where(x => x.BatchId == batchId)
                .Select(x => (DateTime?)x.EvaluatedAt)
                .OrderByDescending(x => x)
                .FirstOrDefaultAsync();

        var latestAhpCalculatedAt =
            await _context.Ahpresults
                .AsNoTracking()
                .Where(x => x.BatchId == batchId)
                .Select(x => (DateTime?)x.CalculatedAt)
                .OrderByDescending(x => x)
                .FirstOrDefaultAsync();

        var currentRoundCounter = 1;
        for (var idx = 0; idx < allApprovals.Count; idx++)
        {
            var app = allApprovals[idx];
            var isLatest = idx == allApprovals.Count - 1;
            var isSuperseded = !isLatest;

            if (isLatest && !app.IsFinal)
            {
                if (string.Equals(app.Status, ApprovalStatus.PendingReevaluation, StringComparison.OrdinalIgnoreCase))
                {
                    if ((currentReadiness?.IsTopsisComplete ?? false) ||
                        (latestTopsisCalculatedAt.HasValue && latestTopsisCalculatedAt.Value > app.ApprovalDate))
                    {
                        isSuperseded = true;
                    }
                }
                else if (string.Equals(app.Status, ApprovalStatus.Rejected, StringComparison.OrdinalIgnoreCase))
                {
                    var mutatedSinceReject =
                        (currentReadiness != null && !currentReadiness.IsTopsisComplete)
                        || (latestTopsisCalculatedAt.HasValue && latestTopsisCalculatedAt.Value > app.ApprovalDate)
                        || (latestScoreEvaluatedAt.HasValue && latestScoreEvaluatedAt.Value > app.ApprovalDate)
                        || (latestAhpCalculatedAt.HasValue && latestAhpCalculatedAt.Value > app.ApprovalDate);
                    if (mutatedSinceReject)
                    {
                        isSuperseded = true;
                    }
                }
            }

            var frozenSelectedCode = app.IsFinal && finalSnapshotPayload?.SelectedSupplierCode != null
                ? finalSnapshotPayload.SelectedSupplierCode
                : app.SelectedSupplier?.SupplierCode;
            var frozenSelectedName = app.IsFinal && finalSnapshotPayload?.SelectedSupplierName != null
                ? finalSnapshotPayload.SelectedSupplierName
                : app.SelectedSupplier?.SupplierName;

            model.DecisionHistory.Add(new DecisionHistoryItemViewModel
            {
                ApprovalId = app.ApprovalId,
                RoundNumber = currentRoundCounter,
                Status = app.Status,
                IsFinal = app.IsFinal,
                IsSuperseded = isSuperseded,
                SelectedSupplierId = app.SelectedSupplierId,
                SelectedSupplierCode = frozenSelectedCode,
                SelectedSupplierName = frozenSelectedName,
                ApprovedByName = app.IsFinal && finalSnapshotPayload?.ActorName != null
                    ? finalSnapshotPayload.ActorName
                    : app.ApprovedByNavigation?.FullName,
                ApprovalDate = app.ApprovalDate,
                Notes = app.Notes
            });

            if (string.Equals(app.Status, ApprovalStatus.PendingReevaluation, StringComparison.OrdinalIgnoreCase))
            {
                currentRoundCounter++;
            }
        }

        model.DecisionHistory = model.DecisionHistory
            .OrderByDescending(x => x.ApprovalDate)
            .ThenByDescending(x => x.ApprovalId)
            .ToList();

        var activeDecision = model.DecisionHistory.FirstOrDefault(x => !x.IsSuperseded);
        if (activeDecision != null)
        {
            model.HasApproval = true;
            model.SelectedSupplierId = activeDecision.SelectedSupplierId;
            model.SelectedSupplierCode = activeDecision.SelectedSupplierCode;
            model.SelectedSupplierName = activeDecision.SelectedSupplierName;
            model.ApprovalStatus = activeDecision.Status;
            model.ApprovalNotes = activeDecision.Notes;
            model.IsFinal = activeDecision.IsFinal;
            model.ApprovalDate = activeDecision.ApprovalDate;
            model.ApprovedByName = activeDecision.ApprovedByName;
        }

        // =====================================================
        // COMPARABLE ROUNDS FOR DIFFING
        // =====================================================
        foreach (var snap in model.RoundSnapshots
            .OrderBy(s => s.CreatedAt)
            .ThenBy(s => s.SnapshotId))
        {
            model.ComparableRounds.Add(new DecisionComparableRoundViewModel
            {
                RoundKey = $"snap-{snap.SnapshotId}",
                RoundNumber = snap.RoundNumber,
                Label = $"Round #{snap.RoundNumber} · {snap.SnapshotType} ({snap.CreatedAt:dd/MM/yyyy HH:mm})",
                SnapshotType = snap.SnapshotType,
                Timestamp = snap.CreatedAt,
                AhpCrValue = snap.AhpCrValue,
                Ranking = snap.Ranking.ToList(),
                Weights = snap.Weights.ToList()
            });
        }

        if (!model.IsFrozenFromSnapshot && model.Ranking.Any() && liveTopsisWs != null)
        {
            var liveTs = latestTopsisCalculatedAt ?? DateTime.UtcNow;
            model.ComparableRounds.Add(new DecisionComparableRoundViewModel
            {
                RoundKey = "live",
                RoundNumber = model.CurrentRoundNumber,
                Label = $"Round #{model.CurrentRoundNumber} · Current ({batch.Status})",
                SnapshotType = $"Current ({batch.Status})",
                Timestamp = liveTs,
                AhpCrValue = liveTopsisWs.HasAHPResult
                    ? Math.Round((decimal)liveTopsisWs.AHPConsistencyRatio, 6)
                    : null,
                Ranking = model.Ranking.ToList(),
                Weights = liveTopsisWs.Criteria
                    .OrderBy(c => c.CriteriaCode)
                    .Select(c => new BatchSnapshotWeightItem
                    {
                        CriteriaId = c.CriteriaId,
                        CriteriaCode = c.CriteriaCode,
                        CriteriaName = c.CriteriaName,
                        WeightValue = c.Weight
                    })
                    .ToList()
            });
        }

        if (model.Ranking.Any())
        {
            model.DefaultOrderAllocation = _orderAllocationService.BuildDefaultRequest(model);
            model.InitialOrderAllocation = _orderAllocationService.Solve(model.DefaultOrderAllocation);
        }

        var postReviewSvc = _postContractReviewService ?? new PostContractReviewService(_context);
        var postContractList = await postReviewSvc.GetReviewsForBatchAsync(batchId);
        model.PostContractSchemaAvailable = postContractList.SchemaAvailable;
        model.ConfirmedDeliveries = await postReviewSvc.GetConfirmedDeliveriesForBatchAsync(batchId);
        model.PostContractReviews = postContractList.Items;

        return model;
    }

    private static DecisionWhatIfPayloadViewModel? BuildWhatIfFromSnapshot(BatchSnapshotPayload snap)
    {
        if (snap.Criteria.Count < 2 || snap.Suppliers.Count < 2 || snap.TopsisResults.Count == 0)
        {
            return null;
        }

        var weightMap = snap.AhpWeights.ToDictionary(w => w.CriteriaId, w => (double)w.WeightValue);
        var orderedCriteria = snap.Criteria.OrderBy(c => c.CriteriaCode).ToList();
        var criteriaModels = new List<DecisionWhatIfCriterionViewModel>(orderedCriteria.Count);
        foreach (var c in orderedCriteria)
        {
            if (!weightMap.TryGetValue(c.CriteriaId, out var w) || w <= 0)
            {
                return null;
            }

            criteriaModels.Add(new DecisionWhatIfCriterionViewModel
            {
                CriteriaId = c.CriteriaId,
                CriteriaCode = c.CriteriaCode,
                CriteriaName = c.CriteriaName,
                CriteriaType = c.CriteriaType,
                BaseWeight = w
            });
        }

        var scoreMap = snap.EvaluationScores.ToDictionary(
            s => (s.SupplierId, s.CriteriaId),
            s => (double)s.ScoreValue);
        var rankingMap = snap.TopsisResults.ToDictionary(r => r.SupplierId, r => r);

        var supplierModels = new List<DecisionWhatIfSupplierViewModel>(snap.Suppliers.Count);
        foreach (var sup in snap.Suppliers.OrderBy(s => s.SupplierCode))
        {
            if (!rankingMap.TryGetValue(sup.SupplierId, out var rankEntry))
            {
                continue;
            }

            var rowScores = new List<double>(orderedCriteria.Count);
            foreach (var c in orderedCriteria)
            {
                if (!scoreMap.TryGetValue((sup.SupplierId, c.CriteriaId), out var val))
                {
                    return null;
                }
                rowScores.Add(val);
            }

            supplierModels.Add(new DecisionWhatIfSupplierViewModel
            {
                SupplierId = sup.SupplierId,
                SupplierCode = sup.SupplierCode,
                SupplierName = sup.SupplierName,
                BaselineRank = rankEntry.RankNo,
                BaselineCloseness = (double)rankEntry.ClosenessCoefficient,
                Scores = rowScores
            });
        }

        return supplierModels.Count >= 2
            ? new DecisionWhatIfPayloadViewModel { Criteria = criteriaModels, Suppliers = supplierModels }
            : null;
    }

    private static DecisionWhatIfPayloadViewModel? BuildWhatIfFromWorkspace(TOPSISViewModel ws)
    {
        if (ws.Criteria.Count < 2 || ws.Suppliers.Count < 2 || ws.Ranking.Count == 0)
        {
            return null;
        }

        var orderedCriteria = ws.Criteria.OrderBy(c => c.CriteriaCode).ToList();
        var criteriaModels = new List<DecisionWhatIfCriterionViewModel>(orderedCriteria.Count);
        foreach (var c in orderedCriteria)
        {
            if (c.Weight <= 0m)
            {
                return null;
            }

            criteriaModels.Add(new DecisionWhatIfCriterionViewModel
            {
                CriteriaId = c.CriteriaId,
                CriteriaCode = c.CriteriaCode,
                CriteriaName = c.CriteriaName,
                CriteriaType = c.CriteriaType,
                BaseWeight = (double)c.Weight
            });
        }

        var rankingMap = ws.Ranking.ToDictionary(r => r.SupplierId, r => r);
        var supplierModels = new List<DecisionWhatIfSupplierViewModel>(ws.Suppliers.Count);
        foreach (var sup in ws.Suppliers.OrderBy(s => s.SupplierCode))
        {
            if (!rankingMap.TryGetValue(sup.SupplierId, out var rankEntry))
            {
                continue;
            }

            var rowScores = new List<double>(orderedCriteria.Count);
            foreach (var c in orderedCriteria)
            {
                if (!sup.Scores.TryGetValue(c.CriteriaId, out var val))
                {
                    return null;
                }
                rowScores.Add((double)val);
            }

            supplierModels.Add(new DecisionWhatIfSupplierViewModel
            {
                SupplierId = sup.SupplierId,
                SupplierCode = sup.SupplierCode,
                SupplierName = sup.SupplierName,
                BaselineRank = rankEntry.RankNo,
                BaselineCloseness = (double)rankEntry.ClosenessCoefficient,
                Scores = rowScores
            });
        }

        return supplierModels.Count >= 2
            ? new DecisionWhatIfPayloadViewModel { Criteria = criteriaModels, Suppliers = supplierModels }
            : null;
    }



    // =========================================================
    // APPROVE
    // =========================================================

    public async Task<int> ApproveAsync(
        int batchId,
        int supplierId,
        int approvedBy,
        string? notes,
        string? expectedRowVersion = null)
    {
        _logger.LogInformation(
            "Approving evaluation result for Batch ID {BatchId} by User {UserId}, selected Supplier ID {SupplierId}.",
            batchId,
            approvedBy,
            supplierId);

        var approvalId = await CreateApprovalAsync(
            batchId,
            supplierId,
            approvedBy,
            notes,
            ApprovalStatus.Approved,
            true,
            expectedRowVersion);

        if (_webhookOutbox == null && _webhookDispatcher != null)
        {
            await _webhookDispatcher.DispatchAsync(
                "decision.approved",
                new { batchId, supplierId, approvedBy, approvalId, approvedAtUtc = DateTime.UtcNow });
        }

        return approvalId;
    }


    // =========================================================
    // REJECT
    // =========================================================

    public async Task<int> RejectAsync(
        int batchId,
        string? notes,
        int approvedBy,
        string? expectedRowVersion = null)
    {
        _logger.LogInformation(
            "Rejecting evaluation result for Batch ID {BatchId} by User {UserId} (Notes: {Notes}).",
            batchId,
            approvedBy,
            notes);

        var approvalId = await CreateApprovalAsync(
            batchId,
            null,
            approvedBy,
            notes,
            ApprovalStatus.Rejected,
            false,
            expectedRowVersion);

        if (_webhookOutbox == null && _webhookDispatcher != null)
        {
            await _webhookDispatcher.DispatchAsync(
                "decision.rejected",
                new { batchId, approvedBy, approvalId, rejectedAtUtc = DateTime.UtcNow });
        }

        return approvalId;
    }


    // =========================================================
    // RE-EVALUATION
    // =========================================================

    public async Task<int> RequestReevaluationAsync(
        int batchId,
        string? notes,
        int approvedBy,
        string? expectedRowVersion = null)
    {
        _logger.LogInformation(
            "Requesting re-evaluation for Batch ID {BatchId} by User {UserId}.",
            batchId,
            approvedBy);

        var strategy = _context.Database.CreateExecutionStrategy();

        var reevalApprovalId = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction =
                await _context.Database
                    .BeginTransactionAsync();

            try
            {
                var batch =
                    await _context.EvaluationBatches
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
                        .Include(x => x.TopsisIdealSolutions)
                        .FirstOrDefaultAsync(
                            x =>
                                x.BatchId ==
                                batchId);

                if (batch == null)
                {
                    throw new BusinessRuleException(
                        "Evaluation Batch không tồn tại.");
                }

                if (batch.Status == BatchStatus.Cancelled)
                {
                    throw new BusinessRuleException(
                        "Batch đã bị huỷ và không thể yêu cầu đánh giá lại.");
                }

                if (batch.Status == BatchStatus.Completed)
                {
                    throw new BusinessRuleException(
                        "Batch đã hoàn tất và không thể yêu cầu đánh giá lại.");
                }

                if (batch.Status != BatchStatus.Evaluating)
                {
                    throw new BusinessRuleException(
                        "Batch chưa ở trạng thái Evaluating.");
                }

                // Always validate RowVersion first before role/business checks
                BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, expectedRowVersion);

                var actorUser = await _context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.UserId == approvedBy);

                if (actorUser == null || !string.Equals(actorUser.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessRuleException("Người thực hiện yêu cầu đánh giá lại không tồn tại hoặc không còn hoạt động.");
                }

                if (!string.Equals(actorUser.Role, UserRole.Administrator, StringComparison.Ordinal) &&
                    !string.Equals(actorUser.Role, UserRole.Manager, StringComparison.Ordinal))
                {
                    throw new BusinessRuleException("Chỉ Administrator hoặc Manager mới có quyền yêu cầu đánh giá lại.");
                }

                var nowUtc = DateTime.UtcNow;

                await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(
                    _context,
                    batch,
                    expectedRowVersion,
                    newStatus: BatchStatus.Evaluating,
                    clearCompletedAt: true);

                var evaluationScores = batch.EvaluationScores.ToList();
                var ahpComparisons = batch.AhppairwiseComparisons.ToList();
                var ahpResult = batch.Ahpresult;
                var ahpWeights = batch.AhpcriteriaWeights.ToList();
                var idealSolutions = batch.TopsisIdealSolutions.ToList();
                var topsisResults = batch.TopsisResults.ToList();
                var groupAssignments = batch.AhpevaluatorAssignments.ToList();
                var groupComparisons = batch.AhpevaluatorComparisons.ToList();
                var lineage = DecisionLineageHelper.EvaluateBatch(batch);

                var approval =
                    new Approval
                    {
                        BatchId = batchId,
                        SelectedSupplierId = null,
                        ApprovedBy = approvedBy,
                        ApprovalDate = nowUtc,
                        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                        Status = ApprovalStatus.PendingReevaluation,
                        IsFinal = false
                    };

                _context.Approvals.Add(approval);
                await _context.SaveChangesAsync();

                var snapshotPayload = await BuildCompleteSnapshotPayloadAsync(
                    batch,
                    "Reevaluation",
                    approvalId: approval.ApprovalId,
                    selectedSupplierId: null,
                    actorUser: actorUser,
                    decidedAtUtc: nowUtc,
                    notes: notes,
                    lineage: lineage,
                    evaluationScores: evaluationScores,
                    ahpComparisons: ahpComparisons,
                    ahpResult: ahpResult,
                    ahpWeights: ahpWeights,
                    idealSolutions: idealSolutions,
                    topsisResults: topsisResults,
                    committeeAssignments: groupAssignments,
                    evaluatorComparisons: groupComparisons);

                _context.BatchRoundSnapshots.Add(new BatchRoundSnapshot
                {
                    BatchId = batchId,
                    SnapshotType = "Reevaluation",
                    SnapshotData = System.Text.Json.JsonSerializer.Serialize(snapshotPayload, SnapshotJsonOptions),
                    CreatedAt = nowUtc,
                    CreatedBy = approvedBy
                });

                if (topsisResults.Any())
                {
                    _context.TopsisResults.RemoveRange(topsisResults);
                }

                if (idealSolutions.Any())
                {
                    _context.TopsisIdealSolutions.RemoveRange(idealSolutions);
                }

                if (ahpResult != null)
                {
                    _context.Ahpresults.Remove(ahpResult);
                }

                if (ahpWeights.Any())
                {
                    _context.AhpcriteriaWeights.RemoveRange(ahpWeights);
                }

                if (ahpComparisons.Any())
                {
                    _context.AhppairwiseComparisons.RemoveRange(ahpComparisons);
                }

                if (evaluationScores.Any())
                {
                    _context.EvaluationScores.RemoveRange(evaluationScores);
                }

                // Reset committee evaluator progress for the new evaluation round (schema-safe for unpatched SQL DBs)
                try
                {
                    if (groupComparisons.Any())
                    {
                        _context.AhpevaluatorComparisons.RemoveRange(groupComparisons);
                    }

                    foreach (var assign in groupAssignments)
                    {
                        assign.Status = GroupAHPService.StatusAssigned;
                        assign.SubmittedAt = null;
                        assign.IndividualCr = null;
                        assign.IsConsistent = null;
                    }
                }
                catch (Exception ex) when (GroupAHPService.IsSchemaMissingException(ex))
                {
                    // Legacy DB without Phase 2 Group AHP tables
                }

                var reevalAuditJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    approval.ApprovalId,
                    BatchId = batchId,
                    Status = ApprovalStatus.PendingReevaluation,
                    IsFinal = false,
                    Notes = approval.Notes,
                    ApprovedBy = approvedBy,
                    ActorUsername = actorUser.Username,
                    DecidedAtUtc = nowUtc
                }, SnapshotJsonOptions);

                _context.AuditLogs.Add(new AuditLog
                {
                    UserId = approvedBy,
                    ActionType = AuditActions.Reevaluate,
                    TargetTable = "Approvals",
                    TargetId = approval.ApprovalId,
                    NewValue = reevalAuditJson,
                    ActionTime = nowUtc,
                    Description = $"Request re-evaluation for Batch #{batchId}. Previous Evaluation, AHP, and TOPSIS data archived and cleared."
                });

                if (_webhookOutbox != null)
                {
                    await _webhookOutbox.StageInCurrentTransactionAsync(
                        "decision.reevaluation_requested",
                        $"batch:{batchId}:approval:{approval.ApprovalId}",
                        new { batchId, approvedBy, approvalId = approval.ApprovalId, requestedAtUtc = nowUtc },
                        nowUtc);
                }

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                return approval.ApprovalId;
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Concurrency conflict when requesting re-evaluation for Batch ID {BatchId}.", batchId);
                throw new BusinessRuleException(BatchConcurrencyHelper.ConcurrencyConflictMessage);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(
                    ex,
                    "Error requesting re-evaluation for Batch ID {BatchId}.",
                    batchId);
                throw;
            }
        });

        if (_webhookOutbox == null && _webhookDispatcher != null)
        {
            await _webhookDispatcher.DispatchAsync(
                "decision.reevaluation_requested",
                new { batchId, approvedBy, approvalId = reevalApprovalId, requestedAtUtc = DateTime.UtcNow });
        }

        return reevalApprovalId;
    }


    // =========================================================
    // CREATE APPROVAL
    // =========================================================

    private async Task<int> CreateApprovalAsync(
        int batchId,
        int? supplierId,
        int approvedBy,
        string? notes,
        string status,
        bool isFinal,
        string? expectedRowVersion = null)
    {
        var strategy = _context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var batch =
                    await _context.EvaluationBatches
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
                        .Include(x => x.TopsisIdealSolutions)
                        .FirstOrDefaultAsync(x => x.BatchId == batchId);

                if (batch == null)
                {
                    throw new BusinessRuleException(
                        "Evaluation Batch không tồn tại.");
                }

                if (batch.Status == BatchStatus.Cancelled)
                {
                    throw new BusinessRuleException(
                        "Batch đã bị huỷ và không thể xử lý kết quả.");
                }

                if (batch.Status == BatchStatus.Completed)
                {
                    throw new BusinessRuleException(
                        "Batch đã hoàn tất và không thể tạo quyết định mới.");
                }

                if (batch.Status != BatchStatus.Evaluating)
                {
                    throw new BusinessRuleException(
                        "Batch chưa ở trạng thái đánh giá và chưa thể xử lý kết quả.");
                }

                if (
                    status != ApprovalStatus.Approved &&
                    status != ApprovalStatus.Rejected &&
                    status != ApprovalStatus.PendingReevaluation)
                {
                    throw new BusinessRuleException(
                        "Trạng thái Approval không hợp lệ.");
                }

                // Enforce optimistic concurrency token check before business/lineage checks
                BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, expectedRowVersion);

                var actorUser = await _context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.UserId == approvedBy);

                if (actorUser == null || !string.Equals(actorUser.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessRuleException("Người phê duyệt không tồn tại hoặc tài khoản đang bị khóa.");
                }

                if (!string.Equals(actorUser.Role, UserRole.Administrator, StringComparison.Ordinal) &&
                    !string.Equals(actorUser.Role, UserRole.Manager, StringComparison.Ordinal))
                {
                    throw new BusinessRuleException("Chỉ Administrator hoặc Manager mới có quyền phê duyệt hoặc từ chối quyết định.");
                }

                var readiness = BatchWorkflowReadinessService.ComputeFromBatchEntity(batch);
                var lineage = DecisionLineageHelper.EvaluateBatch(batch);

                if (
                    status == ApprovalStatus.Rejected ||
                    status == ApprovalStatus.Approved)
                {
                    if (!readiness.IsScoresComplete || !readiness.IsAhpReady || !readiness.IsTopsisComplete)
                    {
                        var reason = !string.IsNullOrWhiteSpace(lineage.StaleReason)
                            ? lineage.StaleReason
                            : $"Không thể {GetDecisionVerb(status)} vì dữ liệu điểm, AHP (CR <= 0.10) hoặc xếp hạng TOPSIS chưa đầy đủ hoặc đã hết hiệu lực. Vui lòng tính lại trước khi phê duyệt.";
                        throw new BusinessRuleException(reason);
                    }

                    await EnsureTopsisCompleteAsync(
                        batchId,
                        batch.Suppliers,
                        status);
                }

                TopsisResult? selectedTopsis = null;
                if (
                    status == ApprovalStatus.Approved &&
                    supplierId.HasValue)
                {
                    var supplierInBatch =
                        batch.Suppliers
                            .Any(x => x.SupplierId == supplierId.Value);

                    if (!supplierInBatch)
                    {
                        throw new BusinessRuleException(
                            "Nhà cung cấp không thuộc Evaluation Batch này.");
                    }

                    selectedTopsis =
                        batch.TopsisResults
                            .FirstOrDefault(x => x.SupplierId == supplierId.Value);

                    if (selectedTopsis == null)
                    {
                        throw new BusinessRuleException(
                            "Nhà cung cấp không có kết quả TOPSIS trong Batch.");
                    }

                    if (selectedTopsis.RankNo <= 0)
                    {
                        throw new BusinessRuleException(
                            "Kết quả TOPSIS của nhà cung cấp không hợp lệ.");
                    }

                    if (selectedTopsis.RankNo != 1 && string.IsNullOrWhiteSpace(notes))
                    {
                        throw new BusinessRuleException(
                            $"Nhà cung cấp được chọn xếp hạng #{selectedTopsis.RankNo} (không phải Hạng 1). Bắt buộc phải nhập lý do giải trình phê duyệt.");
                    }
                }
                else if (status == ApprovalStatus.Approved)
                {
                    throw new BusinessRuleException("Phải chọn nhà cung cấp khi phê duyệt kết quả.");
                }

                var nowUtc = DateTime.UtcNow;

                if (isFinal && status == ApprovalStatus.Approved)
                {
                    await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(
                        _context,
                        batch,
                        expectedRowVersion,
                        newStatus: BatchStatus.Completed,
                        completedAt: nowUtc);
                }
                else
                {
                    await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(
                        _context,
                        batch,
                        expectedRowVersion);
                }

                var approval =
                    new Approval
                    {
                        BatchId = batchId,
                        SelectedSupplierId = supplierId,
                        ApprovedBy = approvedBy,
                        ApprovalDate = nowUtc,
                        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                        Status = status,
                        IsFinal = isFinal
                    };

                _context.Approvals.Add(approval);
                await _context.SaveChangesAsync();

                if (isFinal && status == ApprovalStatus.Approved)
                {
                    var evaluationScores = batch.EvaluationScores.ToList();
                    var ahpComparisons = batch.AhppairwiseComparisons.ToList();
                    var ahpResult = batch.Ahpresult;
                    var ahpWeights = batch.AhpcriteriaWeights.ToList();
                    var idealSolutions = batch.TopsisIdealSolutions.ToList();
                    var topsisResults = batch.TopsisResults.ToList();
                    var committeeAssignments = batch.AhpevaluatorAssignments.ToList();
                    var evaluatorComparisons = batch.AhpevaluatorComparisons.ToList();

                    var finalSnapshotPayload = await BuildCompleteSnapshotPayloadAsync(
                        batch,
                        "FinalApproval",
                        approvalId: approval.ApprovalId,
                        selectedSupplierId: supplierId,
                        actorUser: actorUser,
                        decidedAtUtc: nowUtc,
                        notes: notes,
                        lineage: lineage,
                        evaluationScores: evaluationScores,
                        ahpComparisons: ahpComparisons,
                        ahpResult: ahpResult,
                        ahpWeights: ahpWeights,
                        idealSolutions: idealSolutions,
                        topsisResults: topsisResults,
                        committeeAssignments: committeeAssignments,
                        evaluatorComparisons: evaluatorComparisons);

                    _context.BatchRoundSnapshots.Add(new BatchRoundSnapshot
                    {
                        BatchId = batchId,
                        SnapshotType = "FinalApproval",
                        SnapshotData = System.Text.Json.JsonSerializer.Serialize(finalSnapshotPayload, SnapshotJsonOptions),
                        CreatedAt = nowUtc,
                        CreatedBy = approvedBy
                    });
                }

                var selectedSup = supplierId.HasValue
                    ? batch.Suppliers.FirstOrDefault(s => s.SupplierId == supplierId.Value)
                    : null;

                var auditPayload = System.Text.Json.JsonSerializer.Serialize(new
                {
                    approval.ApprovalId,
                    BatchId = batchId,
                    SupplierId = supplierId,
                    SupplierCode = selectedSup?.SupplierCode,
                    SupplierName = selectedSup?.SupplierName,
                    RankNo = selectedTopsis?.RankNo,
                    ClosenessCoefficient = selectedTopsis?.ClosenessCoefficient,
                    Status = status,
                    IsFinal = isFinal,
                    Notes = approval.Notes,
                    ApprovedBy = approvedBy,
                    ActorUsername = actorUser.Username,
                    ActorRole = actorUser.Role,
                    ApprovalDate = nowUtc,
                    AhpMode = lineage.ExpectedAhpMode,
                    TopsisInputFingerprint = lineage.ExpectedTopsisInputFingerprint
                }, SnapshotJsonOptions);

                _context.AuditLogs.Add(new AuditLog
                {
                    UserId = approvedBy,
                    ActionType = status == ApprovalStatus.Approved ? AuditActions.Approve : AuditActions.Reject,
                    TargetTable = "Approvals",
                    TargetId = approval.ApprovalId,
                    NewValue = auditPayload,
                    ActionTime = nowUtc,
                    Description = status == ApprovalStatus.Approved
                        ? $"Approve supplier {selectedSup?.SupplierCode ?? supplierId?.ToString()} for Batch #{batchId}."
                        : $"Reject decision result for Batch #{batchId}."
                });

                if (_webhookOutbox != null)
                {
                    var eventType = status == ApprovalStatus.Approved ? "decision.approved" : "decision.rejected";
                    object eventPayload = status == ApprovalStatus.Approved
                        ? new { batchId, supplierId, approvedBy, approvalId = approval.ApprovalId, approvedAtUtc = nowUtc }
                        : new { batchId, approvedBy, approvalId = approval.ApprovalId, rejectedAtUtc = nowUtc };
                    await _webhookOutbox.StageInCurrentTransactionAsync(
                        eventType,
                        $"batch:{batchId}:approval:{approval.ApprovalId}",
                        eventPayload,
                        nowUtc);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                _logger.LogInformation(
                    "Recorded approval decision ID {ApprovalId} for Batch {BatchId} with status {Status}.",
                    approval.ApprovalId,
                    batchId,
                    status);

                return approval.ApprovalId;
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Concurrency conflict when updating approval decision for Batch {BatchId}.", batchId);
                throw new BusinessRuleException(BatchConcurrencyHelper.ConcurrencyConflictMessage);
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        });
    }

    private async Task<BatchSnapshotPayload> BuildCompleteSnapshotPayloadAsync(
        EvaluationBatch batch,
        string snapshotType,
        int? approvalId,
        int? selectedSupplierId,
        User actorUser,
        DateTime decidedAtUtc,
        string? notes,
        BatchLineageStatus lineage,
        List<EvaluationScore> evaluationScores,
        List<AhppairwiseComparison> ahpComparisons,
        Ahpresult? ahpResult,
        List<AhpcriteriaWeight> ahpWeights,
        List<TopsisIdealSolution> idealSolutions,
        List<TopsisResult> topsisResults,
        List<AhpevaluatorAssignment> committeeAssignments,
        List<AhpevaluatorComparison> evaluatorComparisons)
    {
        var supplierMap = batch.Suppliers
            .ToDictionary(s => s.SupplierId, s => s);
        var criteriaMap = batch.Criteria
            .ToDictionary(c => c.CriteriaId, c => c);

        var groupInfo = batch.Group != null
            ? (batch.Group.GroupCode, batch.Group.GroupName)
            : await _context.ProductGroups
                .AsNoTracking()
                .Where(g => g.GroupId == batch.GroupId)
                .Select(g => ValueTuple.Create(g.GroupCode, g.GroupName))
                .FirstOrDefaultAsync();

        var existingReevalCount = await _context.BatchRoundSnapshots
            .AsNoTracking()
            .CountAsync(x => x.BatchId == batch.BatchId && x.SnapshotType == "Reevaluation");

        var topsisWs = await _topsisService.GetWorkspaceAsync(batch.BatchId);

        Supplier? selectedSupplier = null;
        if (selectedSupplierId.HasValue)
        {
            supplierMap.TryGetValue(selectedSupplierId.Value, out selectedSupplier);
        }

        var committeeUserIds = committeeAssignments.Select(a => a.UserId).Distinct().ToList();
        var committeeUsers = committeeUserIds.Count > 0
            ? await _context.Users
                .AsNoTracking()
                .Where(u => committeeUserIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId)
            : new Dictionary<int, User>();

        var totalCommitteeWeight = committeeAssignments.Sum(a => a.ExpertWeight);
        var committeeItems = committeeAssignments
            .OrderBy(a => committeeUsers.TryGetValue(a.UserId, out var u) ? u.FullName : string.Empty)
            .ThenBy(a => a.UserId)
            .Select(a =>
            {
                committeeUsers.TryGetValue(a.UserId, out var u);
                return new BatchSnapshotCommitteeMemberItem
                {
                    UserId = a.UserId,
                    Username = u?.Username,
                    FullName = u?.FullName,
                    Role = u?.Role,
                    ExpertWeight = a.ExpertWeight,
                    NormalizedWeightShare = totalCommitteeWeight > 0m
                        ? Math.Round(a.ExpertWeight / totalCommitteeWeight, 6, MidpointRounding.AwayFromZero)
                        : 0m,
                    Status = a.Status,
                    SubmittedAt = a.SubmittedAt,
                    IndividualCr = a.IndividualCr,
                    IsConsistent = a.IsConsistent
                };
            })
            .ToList();

        var evalComparisonItems = evaluatorComparisons
            .OrderBy(c => c.UserId)
            .ThenBy(c => criteriaMap.TryGetValue(c.CriteriaRowId, out var r) ? r.CriteriaCode : string.Empty)
            .ThenBy(c => criteriaMap.TryGetValue(c.CriteriaColId, out var col) ? col.CriteriaCode : string.Empty)
            .Select(c =>
            {
                committeeUsers.TryGetValue(c.UserId, out var u);
                criteriaMap.TryGetValue(c.CriteriaRowId, out var r);
                criteriaMap.TryGetValue(c.CriteriaColId, out var col);
                return new BatchSnapshotEvaluatorComparisonItem
                {
                    UserId = c.UserId,
                    Username = u?.Username,
                    CriteriaRowId = c.CriteriaRowId,
                    CriteriaRowCode = r?.CriteriaCode,
                    CriteriaColId = c.CriteriaColId,
                    CriteriaColCode = col?.CriteriaCode,
                    ComparisonValue = c.ComparisonValue
                };
            })
            .ToList();

        double? consensusScorePercent = null;
        double? meanGeoStdDev = null;
        if (string.Equals(lineage.ExpectedAhpMode, DecisionLineageHelper.ModeGroup, StringComparison.OrdinalIgnoreCase) &&
            batch.Criteria.Count >= 2)
        {
            var orderedCriteria = batch.Criteria.OrderBy(c => c.CriteriaCode).ToList();
            var submitted = committeeAssignments
                .Where(a => string.Equals(a.Status, GroupAHPService.StatusSubmitted, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var compByUser = evaluatorComparisons
                .GroupBy(c => c.UserId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(x => (x.CriteriaRowId, x.CriteriaColId), x => x.ComparisonValue));

            var submissions = new List<(double[,] Matrix, double ExpertWeight)>();
            foreach (var sub in submitted)
            {
                if (compByUser.TryGetValue(sub.UserId, out var map))
                {
                    var n = orderedCriteria.Count;
                    var mat = new double[n, n];
                    var ok = true;
                    for (var i = 0; i < n && ok; i++)
                    {
                        mat[i, i] = 1.0;
                        for (var j = i + 1; j < n; j++)
                        {
                            if (map.TryGetValue((orderedCriteria[i].CriteriaId, orderedCriteria[j].CriteriaId), out var v) && v > 0m)
                            {
                                mat[i, j] = (double)v;
                                mat[j, i] = 1.0 / (double)v;
                            }
                            else
                            {
                                ok = false;
                                break;
                            }
                        }
                    }

                    if (ok)
                    {
                        submissions.Add((mat, (double)sub.ExpertWeight));
                    }
                }
            }

            if (submissions.Count >= 2)
            {
                var ahpCalcSvc = new AHPCalculationService();
                var groupRes = ahpCalcSvc.CalculateGroupAIJ(submissions);
                consensusScorePercent = groupRes.ConsensusScorePercent;
                meanGeoStdDev = Math.Round(groupRes.MeanGeometricStdDev, 4, MidpointRounding.AwayFromZero);
            }
        }

        return new BatchSnapshotPayload
        {
            SchemaVersion = BatchSnapshotPayload.CurrentSchemaVersion,
            BatchId = batch.BatchId,
            BatchCode = batch.BatchCode,
            BatchName = batch.BatchName,
            GroupCode = groupInfo.Item1,
            GroupName = groupInfo.Item2,
            RoundNumber = existingReevalCount + 1,
            SnapshotType = snapshotType,
            MethodVersion = BatchSnapshotPayload.CurrentMethodVersion,
            ApprovalId = approvalId,
            SelectedSupplierId = selectedSupplierId,
            SelectedSupplierCode = selectedSupplier?.SupplierCode,
            SelectedSupplierName = selectedSupplier?.SupplierName,
            ApprovedBy = string.Equals(snapshotType, "FinalApproval", StringComparison.OrdinalIgnoreCase) ? actorUser.UserId : null,
            RequestedBy = string.Equals(snapshotType, "Reevaluation", StringComparison.OrdinalIgnoreCase) ? actorUser.UserId : null,
            ActorName = actorUser.FullName,
            ActorUsername = actorUser.Username,
            ActorRole = actorUser.Role,
            ApprovedAt = string.Equals(snapshotType, "FinalApproval", StringComparison.OrdinalIgnoreCase) ? decidedAtUtc : null,
            RequestedAt = string.Equals(snapshotType, "Reevaluation", StringComparison.OrdinalIgnoreCase) ? decidedAtUtc : null,
            DecidedAtUtc = decidedAtUtc,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            AhpMode = lineage.ExpectedAhpMode,
            AhpInputFingerprint = lineage.AhpInputFingerprint,
            ScoresFingerprint = lineage.ScoresFingerprint,
            TopsisInputFingerprint = lineage.ExpectedTopsisInputFingerprint,
            ConsensusScorePercent = consensusScorePercent,
            MeanGeometricStdDev = meanGeoStdDev,
            Suppliers = batch.Suppliers
                .OrderBy(s => s.SupplierCode)
                .Select(s => new BatchSnapshotSupplierItem
                {
                    SupplierId = s.SupplierId,
                    SupplierCode = s.SupplierCode,
                    SupplierName = s.SupplierName
                })
                .ToList(),
            Criteria = batch.Criteria
                .OrderBy(c => c.CriteriaCode)
                .Select(c => new BatchSnapshotCriterionItem
                {
                    CriteriaId = c.CriteriaId,
                    CriteriaCode = c.CriteriaCode,
                    CriteriaName = c.CriteriaName,
                    CriteriaType = c.CriteriaType,
                    Unit = c.Unit
                })
                .ToList(),
            EvaluationScores = evaluationScores
                .OrderBy(s => supplierMap.TryGetValue(s.SupplierId, out var sup) ? sup.SupplierCode : string.Empty)
                .ThenBy(s => criteriaMap.TryGetValue(s.CriteriaId, out var crit) ? crit.CriteriaCode : string.Empty)
                .Select(s =>
                {
                    supplierMap.TryGetValue(s.SupplierId, out var sup);
                    criteriaMap.TryGetValue(s.CriteriaId, out var crit);
                    return new BatchSnapshotScoreItem
                    {
                        SupplierId = s.SupplierId,
                        SupplierCode = sup?.SupplierCode,
                        SupplierName = sup?.SupplierName,
                        CriteriaId = s.CriteriaId,
                        CriteriaCode = crit?.CriteriaCode,
                        CriteriaName = crit?.CriteriaName,
                        ScoreValue = s.ScoreValue
                    };
                })
                .ToList(),
            AhpComparisons = ahpComparisons
                .OrderBy(c => criteriaMap.TryGetValue(c.CriteriaRowId, out var r) ? r.CriteriaCode : string.Empty)
                .ThenBy(c => criteriaMap.TryGetValue(c.CriteriaColId, out var col) ? col.CriteriaCode : string.Empty)
                .Select(c =>
                {
                    criteriaMap.TryGetValue(c.CriteriaRowId, out var r);
                    criteriaMap.TryGetValue(c.CriteriaColId, out var col);
                    return new BatchSnapshotComparisonItem
                    {
                        CriteriaRowId = c.CriteriaRowId,
                        CriteriaRowCode = r?.CriteriaCode,
                        CriteriaColId = c.CriteriaColId,
                        CriteriaColCode = col?.CriteriaCode,
                        ComparisonValue = c.ComparisonValue
                    };
                })
                .ToList(),
            AhpCommitteeMembers = committeeItems,
            AhpEvaluatorComparisons = evalComparisonItems,
            AhpResult = ahpResult == null
                ? null
                : new BatchSnapshotAhpResultItem
                {
                    LambdaMax = ahpResult.LambdaMax,
                    Civalue = ahpResult.Civalue,
                    Rivalue = ahpResult.Rivalue,
                    Crvalue = ahpResult.Crvalue,
                    IsConsistent = ahpResult.IsConsistent,
                    N = batch.Criteria.Count
                },
            AhpWeights = ahpWeights
                .OrderBy(w => criteriaMap.TryGetValue(w.CriteriaId, out var crit) ? crit.CriteriaCode : string.Empty)
                .Select(w =>
                {
                    criteriaMap.TryGetValue(w.CriteriaId, out var crit);
                    return new BatchSnapshotWeightItem
                    {
                        CriteriaId = w.CriteriaId,
                        CriteriaCode = crit?.CriteriaCode,
                        CriteriaName = crit?.CriteriaName,
                        WeightValue = w.WeightValue
                    };
                })
                .ToList(),
            TopsisIdeals = idealSolutions
                .OrderBy(i => criteriaMap.TryGetValue(i.CriteriaId, out var crit) ? crit.CriteriaCode : string.Empty)
                .Select(i =>
                {
                    criteriaMap.TryGetValue(i.CriteriaId, out var crit);
                    return new BatchSnapshotIdealItem
                    {
                        CriteriaId = i.CriteriaId,
                        CriteriaCode = crit?.CriteriaCode,
                        CriteriaName = crit?.CriteriaName,
                        CriteriaType = crit?.CriteriaType,
                        Unit = crit?.Unit,
                        Pisvalue = i.Pisvalue,
                        Nisvalue = i.Nisvalue
                    };
                })
                .ToList(),
            TopsisResults = topsisResults
                .OrderBy(r => r.RankNo)
                .Select(r =>
                {
                    supplierMap.TryGetValue(r.SupplierId, out var sup);
                    return new BatchSnapshotTopsisResultItem
                    {
                        SupplierId = r.SupplierId,
                        SupplierCode = sup?.SupplierCode,
                        SupplierName = sup?.SupplierName,
                        DistanceToPis = r.DistanceToPis,
                        DistanceToNis = r.DistanceToNis,
                        ClosenessCoefficient = r.ClosenessCoefficient,
                        RankNo = r.RankNo
                    };
                })
                .ToList(),
            NormalizedMatrix = topsisWs?.NormalizedMatrix ?? new List<TOPSISMatrixRowViewModel>(),
            WeightedMatrix = topsisWs?.WeightedMatrix ?? new List<TOPSISMatrixRowViewModel>(),
            SensitivityAnalysis = topsisWs?.SensitivityAnalysis
        };
    }


    // =========================================================
    // VALIDATE TOPSIS COMPLETENESS
    // =========================================================

    private async Task EnsureTopsisCompleteAsync(
        int batchId,
        ICollection<Supplier> batchSuppliers,
        string action)
    {
        var supplierIds =
            batchSuppliers
                .Select(
                    x =>
                        x.SupplierId)
                .ToHashSet();


        if (supplierIds.Count < 2)
        {
            throw new BusinessRuleException(
                "Batch phải có ít nhất 2 nhà cung cấp.");
        }


        var topsisSupplierIds =
            await _context.TopsisResults
                .AsNoTracking()
                .Where(
                    x =>
                        x.BatchId ==
                        batchId)
                .Select(
                    x =>
                        x.SupplierId)
                .ToListAsync();


        var topsisSet =
            topsisSupplierIds
                .ToHashSet();


        if (
            topsisSet.Count !=
            supplierIds.Count ||
            !supplierIds.SetEquals(
                topsisSet))
        {
            throw new BusinessRuleException(
                $"Không thể {GetDecisionVerb(action)} " +
                "vì kết quả TOPSIS chưa hoàn tất " +
                "cho toàn bộ nhà cung cấp trong Batch.");
        }


        var invalidRank =
            await _context.TopsisResults
                .AsNoTracking()
                .Where(
                    x =>
                        x.BatchId ==
                            batchId
                        &&
                        x.RankNo <= 0)
                .AnyAsync();


        if (invalidRank)
        {
            throw new BusinessRuleException(
                "Kết quả TOPSIS chứa thứ hạng không hợp lệ.");
        }
    }


    // =========================================================
    // DECISION VERB
    // =========================================================

    private static string GetDecisionVerb(
        string action)
    {
        return action switch
        {
            ApprovalStatus.Approved =>
                "phê duyệt",

            ApprovalStatus.Rejected =>
                "từ chối",

            _ =>
                "xử lý"
        };
    }
}
