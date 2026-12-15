using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class GroupAHPService
{
    public const string StatusAssigned = "Assigned";
    public const string StatusDraft = "Draft";
    public const string StatusSubmitted = "Submitted";

    private readonly ApplicationDbContext _context;
    private readonly AHPCalculationService _calculationService;
    private readonly ILogger<GroupAHPService> _logger;

    public GroupAHPService(
        ApplicationDbContext context,
        AHPCalculationService calculationService,
        ILogger<GroupAHPService>? logger = null)
    {
        _context = context;
        _calculationService = calculationService;
        _logger = logger ?? NullLogger<GroupAHPService>.Instance;
    }

    public sealed class ExpertSaveResult
    {
        public string Status { get; init; } = StatusDraft;
        public AHPCalculationResult Calculation { get; init; } = new();
    }

    public sealed class AggregateConsensusResult
    {
        public AHPCalculationService.GroupAHPCalculationResult GroupCalculation { get; init; } = new();
        public int SubmittedEvaluatorCount { get; init; }
        public AHPResultViewModel AhpResult { get; init; } = new();
    }

    public async Task<GroupAHPWorkspaceViewModel> GetGroupWorkspaceAsync(
        int batchId,
        int? currentUserId)
    {
        try
        {
            var batch = await _context.EvaluationBatches
                .AsNoTracking()
                .Include(b => b.Criteria)
                .FirstOrDefaultAsync(b => b.BatchId == batchId);

            if (batch == null)
            {
                return new GroupAHPWorkspaceViewModel { SchemaAvailable = true, CurrentUserId = currentUserId };
            }

            var criteria = batch.Criteria.OrderBy(c => c.CriteriaCode).ToList();

            var assignments = await _context.AhpevaluatorAssignments
                .AsNoTracking()
                .Include(a => a.User)
                .Where(a => a.BatchId == batchId)
                .OrderBy(a => a.User.FullName)
                .ThenBy(a => a.UserId)
                .ToListAsync();

            var totalWeight = assignments.Sum(a => (double)a.ExpertWeight);
            var assignmentMap = assignments.ToDictionary(a => a.UserId);

            var eligibleUsers = await _context.Users
                .AsNoTracking()
                .Where(u => u.Status == EntityStatus.Active &&
                            (u.Role == UserRole.Expert || u.Role == UserRole.Administrator))
                .OrderBy(u => u.Role == UserRole.Expert ? 0 : 1)
                .ThenBy(u => u.FullName)
                .ToListAsync();

            var assignmentVms = assignments.Select(a => new GroupAHPEvaluatorStatusViewModel
            {
                AssignmentId = a.AssignmentId,
                UserId = a.UserId,
                Username = a.User.Username,
                FullName = a.User.FullName,
                Role = a.User.Role,
                ExpertWeight = a.ExpertWeight,
                NormalizedWeightPercent = totalWeight > 0 ? Math.Round((double)a.ExpertWeight * 100.0 / totalWeight, 1) : 0.0,
                Status = a.Status,
                AssignedAt = a.AssignedAt,
                SubmittedAt = a.SubmittedAt,
                IndividualCR = a.IndividualCr.HasValue ? (double)a.IndividualCr.Value : null,
                IsConsistent = a.IsConsistent
            }).ToList();

            var eligibleVms = eligibleUsers.Select(u =>
            {
                assignmentMap.TryGetValue(u.UserId, out var existing);
                return new GroupAHPEligibleExpertViewModel
                {
                    UserId = u.UserId,
                    Username = u.Username,
                    FullName = u.FullName,
                    Role = u.Role,
                    IsAssigned = existing != null,
                    ExpertWeight = existing?.ExpertWeight ?? 1.0000m,
                    AssignmentStatus = existing?.Status
                };
            }).ToList();

            var ws = new GroupAHPWorkspaceViewModel
            {
                SchemaAvailable = true,
                CurrentUserId = currentUserId,
                Assignments = assignmentVms,
                EligibleExperts = eligibleVms
            };

            if (currentUserId.HasValue)
            {
                ws.CurrentUserAssignment = assignmentVms.FirstOrDefault(a => a.UserId == currentUserId.Value);
                ws.IsCurrentUserAssigned = ws.CurrentUserAssignment != null;
            }

            if (assignments.Count == 0 || criteria.Count < 2)
            {
                return ws;
            }

            var allExpertComparisons = await _context.AhpevaluatorComparisons
                .AsNoTracking()
                .Where(c => c.BatchId == batchId)
                .ToListAsync();

            var compByUser = allExpertComparisons
                .GroupBy(c => c.UserId)
                .ToDictionary(
                    g => g.Key,
                    g => g.ToDictionary(x => (x.CriteriaRowId, x.CriteriaColId), x => x.ComparisonValue));

            if (ws.IsCurrentUserAssigned && currentUserId.HasValue &&
                compByUser.TryGetValue(currentUserId.Value, out var myMap))
            {
                foreach (var kvp in myMap)
                {
                    ws.CurrentUserValues[$"{kvp.Key.CriteriaRowId}_{kvp.Key.CriteriaColId}"] = kvp.Value;
                }

                if (criteria.Count >= 3 && TryBuildMatrix(criteria, myMap, out var myMatrix))
                {
                    var critTuples = criteria
                        .Select(c => (c.CriteriaId, c.CriteriaCode, c.CriteriaName))
                        .ToList();
                    ws.CurrentUserTransitivityCycles =
                        _calculationService.DetectTransitivityCycles(myMatrix, critTuples);

                    var myCalc = _calculationService.Calculate(myMatrix);
                    if (!myCalc.IsConsistent)
                    {
                        var rawSug = _calculationService.AnalyzeInconsistencies(myMatrix, myCalc, maxSuggestions: 3);
                        ws.CurrentUserSuggestions = MapSuggestions(criteria, myCalc.CRValue, rawSug);
                    }
                }
            }

            foreach (var criterion in criteria)
            {
                ws.CurrentUserValues[$"{criterion.CriteriaId}_{criterion.CriteriaId}"] = 1m;
            }

            ws.ConsensusPreview = BuildConsensusPreview(criteria, assignments, compByUser);
            PopulateEvaluatorBiasDiagnostics(criteria, assignments, assignmentVms, compByUser, ws.ConsensusPreview);
            return ws;
        }
        catch (Exception ex) when (IsSchemaMissingException(ex))
        {
            _logger.LogWarning(ex, "Group AHP schema tables are not yet provisioned on the connected SQL database.");
            return new GroupAHPWorkspaceViewModel { SchemaAvailable = false, CurrentUserId = currentUserId };
        }
    }

    public async Task SaveCommitteeAsync(
        int batchId,
        IReadOnlyList<GroupAHPCommitteeMemberInput> members,
        string? expectedRowVersion)
    {
        var batch = await _context.EvaluationBatches
            .Include(b => b.Criteria)
            .FirstOrDefaultAsync(b => b.BatchId == batchId)
            ?? throw new BusinessRuleException("Evaluation Batch does not exist.");

        EnsureBatchIsEvaluating(batch.Status);
        BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, expectedRowVersion);

        if (batch.Criteria.Count < 2)
        {
            throw new BusinessRuleException("Evaluation Batch must have at least 2 criteria for Group AHP.");
        }

        var selected = (members ?? Array.Empty<GroupAHPCommitteeMemberInput>())
            .Where(m => m.Selected)
            .ToList();

        if (selected.Count == 1)
        {
            throw new BusinessRuleException("Group AHP committee requires at least 2 evaluators, or select 0 evaluators to use Single AHP mode.");
        }

        if (selected.Select(m => m.UserId).Distinct().Count() != selected.Count)
        {
            throw new BusinessRuleException("Duplicate evaluator selected in committee configuration.");
        }

        var selectedIds = selected.Select(m => m.UserId).ToList();
        var usersById = await _context.Users
            .AsNoTracking()
            .Where(u => selectedIds.Contains(u.UserId))
            .ToDictionaryAsync(u => u.UserId);

        foreach (var item in selected)
        {
            if (!usersById.TryGetValue(item.UserId, out var user) ||
                !string.Equals(user.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException($"Selected evaluator (User ID {item.UserId}) is not active.");
            }

            if (!string.Equals(user.Role, UserRole.Expert, StringComparison.Ordinal) &&
                !string.Equals(user.Role, UserRole.Administrator, StringComparison.Ordinal))
            {
                throw new BusinessRuleException($"User '{user.FullName}' does not hold an Expert or Administrator role.");
            }

            if (item.ExpertWeight < 0.1m || item.ExpertWeight > 10.0m)
            {
                throw new BusinessRuleException($"Expert weight for '{user.FullName}' must be between 0.1 and 10.0.");
            }
        }

        // No-op guard: saving the identical ordered (UserId, Weight) committee configuration preserves RowVersion and downstream results
        var preExistingAssignments = await _context.AhpevaluatorAssignments
            .AsNoTracking()
            .Where(a => a.BatchId == batchId)
            .OrderBy(a => a.UserId)
            .Select(a => new { a.UserId, a.ExpertWeight })
            .ToListAsync();

        var normalizedSelected = selected
            .OrderBy(m => m.UserId)
            .Select(m => (m.UserId, Weight: Math.Round(m.ExpertWeight, 4, MidpointRounding.AwayFromZero)))
            .ToList();

        var isCommitteeUnchanged = preExistingAssignments.Count == normalizedSelected.Count &&
            preExistingAssignments.Zip(normalizedSelected, (a, b) =>
                a.UserId == b.UserId &&
                Math.Round(a.ExpertWeight, 4, MidpointRounding.AwayFromZero) == b.Weight)
            .All(eq => eq);

        if (isCommitteeUnchanged)
        {
            return;
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(_context, batch, expectedRowVersion);

                var existingAssignments = await _context.AhpevaluatorAssignments
                    .Where(a => a.BatchId == batchId)
                    .ToListAsync();

                var selectedSet = selected.Select(m => m.UserId).ToHashSet();
                var toRemove = existingAssignments.Where(a => !selectedSet.Contains(a.UserId)).ToList();
                var removedUserIds = toRemove.Select(a => a.UserId).ToHashSet();

                if (removedUserIds.Count > 0)
                {
                    var orphanComparisons = await _context.AhpevaluatorComparisons
                        .Where(c => c.BatchId == batchId && removedUserIds.Contains(c.UserId))
                        .ToListAsync();
                    if (orphanComparisons.Count > 0)
                    {
                        _context.AhpevaluatorComparisons.RemoveRange(orphanComparisons);
                    }
                    _context.AhpevaluatorAssignments.RemoveRange(toRemove);
                }

                var existingByUser = existingAssignments.ToDictionary(a => a.UserId);
                var now = DateTime.UtcNow;

                foreach (var item in selected)
                {
                    var normalizedWeight = Math.Round(item.ExpertWeight, 4, MidpointRounding.AwayFromZero);
                    if (existingByUser.TryGetValue(item.UserId, out var existing))
                    {
                        existing.ExpertWeight = normalizedWeight;
                    }
                    else
                    {
                        _context.AhpevaluatorAssignments.Add(new AhpevaluatorAssignment
                        {
                            BatchId = batchId,
                            UserId = item.UserId,
                            ExpertWeight = normalizedWeight,
                            Status = StatusAssigned,
                            AssignedAt = now
                        });
                    }
                }

                await InvalidateConsensusAndTopsisAsync(batchId);

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Concurrency conflict saving Group AHP committee for batch {BatchId}.", batchId);
                throw new BusinessRuleException(BatchConcurrencyHelper.ConcurrencyConflictMessage);
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        });
    }

    public async Task<ExpertSaveResult> SaveExpertComparisonsAsync(
        AHPComparisonInputViewModel model,
        int expertUserId,
        bool submitFinal)
    {
        ArgumentNullException.ThrowIfNull(model);

        var batch = await _context.EvaluationBatches
            .Include(b => b.Criteria)
            .FirstOrDefaultAsync(b => b.BatchId == model.BatchId)
            ?? throw new BusinessRuleException("Evaluation Batch does not exist.");

        EnsureBatchIsEvaluating(batch.Status);
        BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, model.RowVersion);

        var criteria = batch.Criteria.OrderBy(c => c.CriteriaCode).ToList();
        if (criteria.Count < 2)
        {
            throw new BusinessRuleException("Evaluation Batch must have at least 2 criteria.");
        }

        var assignment = await _context.AhpevaluatorAssignments
            .FirstOrDefaultAsync(a => a.BatchId == model.BatchId && a.UserId == expertUserId)
            ?? throw new BusinessRuleException("You are not assigned to this batch's AHP evaluation committee.");

        if (model.Comparisons == null || model.Comparisons.Count == 0)
        {
            throw new BusinessRuleException("AHP comparison pairs cannot be empty.");
        }

        var criteriaIds = criteria.Select(c => c.CriteriaId).ToHashSet();
        var expectedPairCount = criteria.Count * (criteria.Count - 1) / 2;
        if (model.Comparisons.Count != expectedPairCount)
        {
            throw new BusinessRuleException($"All {expectedPairCount} pairwise comparisons are required.");
        }

        var resolvedPairs = new Dictionary<(int RowId, int ColId), (decimal Direct, decimal Reciprocal)>();
        var unorderedPairs = new HashSet<(int MinId, int MaxId)>();

        foreach (var item in model.Comparisons)
        {
            if (!criteriaIds.Contains(item.CriteriaRowId) || !criteriaIds.Contains(item.CriteriaColId) ||
                item.CriteriaRowId == item.CriteriaColId)
            {
                throw new BusinessRuleException("Invalid criterion pair submitted.");
            }

            var minId = Math.Min(item.CriteriaRowId, item.CriteriaColId);
            var maxId = Math.Max(item.CriteriaRowId, item.CriteriaColId);
            if (!unorderedPairs.Add((minId, maxId)))
            {
                throw new BusinessRuleException("Duplicate criterion pair submitted.");
            }

            decimal directVal;
            decimal reciprocalVal;
            if (!string.IsNullOrWhiteSpace(item.ScaleCode) && SaatyScale.TryParse(item.ScaleCode, out var saaty))
            {
                directVal = saaty.DirectValue;
                reciprocalVal = saaty.ReciprocalValue;
            }
            else if (SaatyScale.TryFromDecimal(item.Value, out var saatyFromVal))
            {
                directVal = saatyFromVal.DirectValue;
                reciprocalVal = saatyFromVal.ReciprocalValue;
            }
            else
            {
                throw new BusinessRuleException("Expert pairwise comparison values must belong to the canonical Saaty scale (1/9 to 9).");
            }

            resolvedPairs[(item.CriteriaRowId, item.CriteriaColId)] = (directVal, reciprocalVal);
        }

        var n = criteria.Count;
        var matrix = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            matrix[i, i] = 1.0;
            for (var j = i + 1; j < n; j++)
            {
                var rId = criteria[i].CriteriaId;
                var cId = criteria[j].CriteriaId;
                if (resolvedPairs.TryGetValue((rId, cId), out var p))
                {
                    matrix[i, j] = (double)p.Direct;
                    matrix[j, i] = (double)p.Reciprocal;
                }
                else if (resolvedPairs.TryGetValue((cId, rId), out var rev))
                {
                    matrix[i, j] = (double)rev.Reciprocal;
                    matrix[j, i] = (double)rev.Direct;
                }
                else
                {
                    throw new BusinessRuleException("Missing pairwise comparison entry.");
                }
            }
        }

        var calc = _calculationService.Calculate(matrix);
        if (submitFinal && !calc.IsConsistent)
        {
            throw new BusinessRuleException(
                $"Cannot submit inconsistent individual matrix (CR = {calc.CRValue:0.0000} > 0.10). Please adjust conflicting judgments or click 'Save Draft'.");
        }

        var now = DateTime.UtcNow;
        var newStatus = submitFinal ? StatusSubmitted : StatusDraft;
        var wasSubmitted = string.Equals(assignment.Status, StatusSubmitted, StringComparison.OrdinalIgnoreCase);

        // No-op detection for expert matrix save (identical cells and status)
        var existingExpertComps = await _context.AhpevaluatorComparisons
            .AsNoTracking()
            .Where(c => c.BatchId == model.BatchId && c.UserId == expertUserId)
            .ToListAsync();

        if (string.Equals(assignment.Status, newStatus, StringComparison.OrdinalIgnoreCase) &&
            existingExpertComps.Count == n * n)
        {
            var existingMap = existingExpertComps.ToDictionary(
                c => (c.CriteriaRowId, c.CriteriaColId),
                c => c.ComparisonValue);

            var diagonalMatches = criteria.All(c =>
                existingMap.TryGetValue((c.CriteriaId, c.CriteriaId), out var d) &&
                Math.Abs(d - 1m) <= 0.0001m);

            var pairsMatch = diagonalMatches && resolvedPairs.All(kvp =>
                existingMap.TryGetValue((kvp.Key.RowId, kvp.Key.ColId), out var directExisting) &&
                Math.Abs(directExisting - kvp.Value.Direct) <= 0.0001m &&
                existingMap.TryGetValue((kvp.Key.ColId, kvp.Key.RowId), out var recipExisting) &&
                Math.Abs(recipExisting - kvp.Value.Reciprocal) <= 0.0001m);

            if (pairsMatch)
            {
                return new ExpertSaveResult
                {
                    Status = assignment.Status,
                    Calculation = calc
                };
            }
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(_context, batch, model.RowVersion);

                var oldRows = await _context.AhpevaluatorComparisons
                    .Where(c => c.BatchId == model.BatchId && c.UserId == expertUserId)
                    .ToListAsync();
                if (oldRows.Count > 0)
                {
                    _context.AhpevaluatorComparisons.RemoveRange(oldRows);
                }

                foreach (var criterion in criteria)
                {
                    _context.AhpevaluatorComparisons.Add(new AhpevaluatorComparison
                    {
                        BatchId = model.BatchId,
                        UserId = expertUserId,
                        CriteriaRowId = criterion.CriteriaId,
                        CriteriaColId = criterion.CriteriaId,
                        ComparisonValue = 1m,
                        EvaluatedAt = now
                    });
                }

                foreach (var kvp in resolvedPairs)
                {
                    _context.AhpevaluatorComparisons.Add(new AhpevaluatorComparison
                    {
                        BatchId = model.BatchId,
                        UserId = expertUserId,
                        CriteriaRowId = kvp.Key.RowId,
                        CriteriaColId = kvp.Key.ColId,
                        ComparisonValue = kvp.Value.Direct,
                        EvaluatedAt = now
                    });

                    _context.AhpevaluatorComparisons.Add(new AhpevaluatorComparison
                    {
                        BatchId = model.BatchId,
                        UserId = expertUserId,
                        CriteriaRowId = kvp.Key.ColId,
                        CriteriaColId = kvp.Key.RowId,
                        ComparisonValue = kvp.Value.Reciprocal,
                        EvaluatedAt = now
                    });
                }

                assignment.IndividualCr = ToDecimal(calc.CRValue);
                assignment.IsConsistent = calc.IsConsistent;
                assignment.Status = newStatus;
                assignment.SubmittedAt = submitFinal ? now : null;

                // Any submission change or un-submission of a submitted ballot invalidates aggregated consensus and TOPSIS
                if (submitFinal || wasSubmitted)
                {
                    await InvalidateConsensusAndTopsisAsync(model.BatchId);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Concurrency conflict saving expert AHP matrix for batch {BatchId}, user {UserId}.", model.BatchId, expertUserId);
                throw new BusinessRuleException(BatchConcurrencyHelper.ConcurrencyConflictMessage);
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        });

        return new ExpertSaveResult
        {
            Status = newStatus,
            Calculation = calc
        };
    }

    public async Task<AggregateConsensusResult> AggregateConsensusAsync(
        int batchId,
        int actorUserId,
        string? expectedRowVersion)
    {
        var batch = await _context.EvaluationBatches
            .Include(b => b.Criteria)
            .FirstOrDefaultAsync(b => b.BatchId == batchId)
            ?? throw new BusinessRuleException("Evaluation Batch does not exist.");

        EnsureBatchIsEvaluating(batch.Status);
        BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, expectedRowVersion);

        var criteria = batch.Criteria.OrderBy(c => c.CriteriaCode).ToList();
        if (criteria.Count < 2)
        {
            throw new BusinessRuleException("Evaluation Batch must have at least 2 criteria.");
        }

        var assignments = await _context.AhpevaluatorAssignments
            .Include(a => a.User)
            .Where(a => a.BatchId == batchId)
            .OrderBy(a => a.User.FullName)
            .ThenBy(a => a.UserId)
            .ToListAsync();

        var submitted = assignments
            .Where(a => string.Equals(a.Status, StatusSubmitted, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (submitted.Count < 2)
        {
            throw new BusinessRuleException("At least 2 committee evaluators must submit consistent matrices before aggregating consensus.");
        }

        var allComparisons = await _context.AhpevaluatorComparisons
            .AsNoTracking()
            .Where(c => c.BatchId == batchId)
            .ToListAsync();

        var compByUser = allComparisons
            .GroupBy(c => c.UserId)
            .ToDictionary(
                g => g.Key,
                g => g.ToDictionary(x => (x.CriteriaRowId, x.CriteriaColId), x => x.ComparisonValue));

        var submissions = new List<(double[,] Matrix, double ExpertWeight)>(submitted.Count);
        foreach (var eval in submitted)
        {
            if (!compByUser.TryGetValue(eval.UserId, out var map) || !TryBuildMatrix(criteria, map, out var mat))
            {
                throw new BusinessRuleException($"Submitted matrix for evaluator '{eval.User.FullName}' is incomplete.");
            }

            var indCalc = _calculationService.Calculate(mat);
            if (!indCalc.IsConsistent)
            {
                throw new BusinessRuleException(
                    $"Submitted matrix for evaluator '{eval.User.FullName}' is inconsistent (CR = {indCalc.CRValue:0.0000}).");
            }

            submissions.Add((mat, (double)eval.ExpertWeight));
        }

        var groupCalc = _calculationService.CalculateGroupAIJ(submissions);
        var ahpCalc = groupCalc.AhpResult;
        var n = criteria.Count;
        var now = DateTime.UtcNow;

        var pairwiseToInsert = new List<AhppairwiseComparison>(n * n);
        for (var i = 0; i < n; i++)
        {
            pairwiseToInsert.Add(new AhppairwiseComparison
            {
                BatchId = batchId,
                CriteriaRowId = criteria[i].CriteriaId,
                CriteriaColId = criteria[i].CriteriaId,
                ComparisonValue = 1m,
                EvaluatedBy = actorUserId,
                EvaluatedAt = now
            });

            for (var j = i + 1; j < n; j++)
            {
                var upper = Math.Clamp(
                    Math.Round(Convert.ToDecimal(groupCalc.ConsensusMatrix[i, j]), 4, MidpointRounding.AwayFromZero),
                    0.1111m,
                    9.0000m);
                var lower = Math.Clamp(
                    Math.Round(1m / upper, 4, MidpointRounding.AwayFromZero),
                    0.1111m,
                    9.0000m);

                pairwiseToInsert.Add(new AhppairwiseComparison
                {
                    BatchId = batchId,
                    CriteriaRowId = criteria[i].CriteriaId,
                    CriteriaColId = criteria[j].CriteriaId,
                    ComparisonValue = upper,
                    EvaluatedBy = actorUserId,
                    EvaluatedAt = now
                });

                pairwiseToInsert.Add(new AhppairwiseComparison
                {
                    BatchId = batchId,
                    CriteriaRowId = criteria[j].CriteriaId,
                    CriteriaColId = criteria[i].CriteriaId,
                    ComparisonValue = lower,
                    EvaluatedBy = actorUserId,
                    EvaluatedAt = now
                });
            }
        }

        var (_, inputFingerprint) = DecisionLineageHelper.ComputeAhpInputFingerprint(
            criteria,
            pairwiseToInsert,
            assignments,
            allComparisons);

        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(_context, batch, expectedRowVersion);

                await InvalidateConsensusAndTopsisAsync(batchId);

                _context.AhppairwiseComparisons.AddRange(pairwiseToInsert);

                _context.Ahpresults.Add(new Ahpresult
                {
                    BatchId = batchId,
                    LambdaMax = ToDecimal(ahpCalc.LambdaMax),
                    Civalue = ToDecimal(ahpCalc.CIValue),
                    Rivalue = ToDecimal(ahpCalc.RIValue),
                    Crvalue = ToDecimal(ahpCalc.CRValue),
                    IsConsistent = ahpCalc.IsConsistent,
                    N = n,
                    CalculatedAt = now,
                    AhpMode = DecisionLineageHelper.ModeGroup,
                    InputFingerprint = inputFingerprint
                });

                for (var i = 0; i < n; i++)
                {
                    _context.AhpcriteriaWeights.Add(new AhpcriteriaWeight
                    {
                        BatchId = batchId,
                        CriteriaId = criteria[i].CriteriaId,
                        WeightValue = ToDecimal(ahpCalc.Weights[i])
                    });
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Concurrency conflict aggregating Group AHP consensus for batch {BatchId}.", batchId);
                throw new BusinessRuleException(BatchConcurrencyHelper.ConcurrencyConflictMessage);
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        });

        var resultVm = new AHPResultViewModel
        {
            HasResult = true,
            BatchId = batchId,
            CriteriaCount = n,
            LambdaMax = ahpCalc.LambdaMax,
            CIValue = ahpCalc.CIValue,
            RIValue = ahpCalc.RIValue,
            CRValue = ahpCalc.CRValue,
            IsConsistent = ahpCalc.IsConsistent,
            CalculatedAt = now,
            Weights = criteria.Select((c, idx) => new AHPWeightViewModel
            {
                CriteriaId = c.CriteriaId,
                CriteriaCode = c.CriteriaCode,
                CriteriaName = c.CriteriaName,
                WeightValue = ahpCalc.Weights[idx]
            }).ToList()
        };

        return new AggregateConsensusResult
        {
            GroupCalculation = groupCalc,
            SubmittedEvaluatorCount = submitted.Count,
            AhpResult = resultVm
        };
    }

    private GroupAHPConsensusPreviewViewModel BuildConsensusPreview(
        IReadOnlyList<Criterion> criteria,
        IReadOnlyList<AhpevaluatorAssignment> assignments,
        Dictionary<int, Dictionary<(int CriteriaRowId, int CriteriaColId), decimal>> compByUser)
    {
        var submitted = assignments
            .Where(a => string.Equals(a.Status, StatusSubmitted, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var validSubmissions = new List<(AhpevaluatorAssignment Assignment, double[,] Matrix)>();
        foreach (var eval in submitted)
        {
            if (compByUser.TryGetValue(eval.UserId, out var map) && TryBuildMatrix(criteria, map, out var mat))
            {
                var indCalc = _calculationService.Calculate(mat);
                if (indCalc.IsConsistent)
                {
                    validSubmissions.Add((eval, mat));
                }
            }
        }

        if (validSubmissions.Count < 2)
        {
            return new GroupAHPConsensusPreviewViewModel
            {
                HasPreview = false,
                CanAggregate = false,
                SubmittedCount = submitted.Count,
                ConsistentSubmittedCount = validSubmissions.Count,
                TotalAssignedCount = assignments.Count,
                BlockReason = $"Waiting for consistent submissions ({validSubmissions.Count}/2 minimum submitted)."
            };
        }

        var groupCalc = _calculationService.CalculateGroupAIJ(
            validSubmissions.Select(v => (v.Matrix, (double)v.Assignment.ExpertWeight)).ToList());

        var pairVms = new List<GroupAHPPairConsensusViewModel>(groupCalc.PairConsensus.Count);
        foreach (var p in groupCalc.PairConsensus)
        {
            var rCrit = criteria[p.RowIndex];
            var cCrit = criteria[p.ColIndex];

            var judgments = new List<GroupAHPExpertJudgmentItem>(validSubmissions.Count);
            for (var k = 0; k < validSubmissions.Count; k++)
            {
                var valDec = Math.Round((decimal)p.ExpertValues[k], 4, MidpointRounding.AwayFromZero);
                judgments.Add(new GroupAHPExpertJudgmentItem
                {
                    UserId = validSubmissions[k].Assignment.UserId,
                    FullName = validSubmissions[k].Assignment.User.FullName,
                    ComparisonValue = valDec,
                    DisplayCode = SaatyScale.FormatCanonicalFraction(valDec)
                });
            }

            var aggDec = Math.Round((decimal)p.AggregatedValue, 4, MidpointRounding.AwayFromZero);
            var aggDisplay = SaatyScale.TryFromDecimal(aggDec, out var matched)
                ? matched.Code
                : FormatContinuousRatio(p.AggregatedValue);

            pairVms.Add(new GroupAHPPairConsensusViewModel
            {
                CriteriaRowId = rCrit.CriteriaId,
                CriteriaRowCode = rCrit.CriteriaCode,
                CriteriaRowName = rCrit.CriteriaName,
                CriteriaColId = cCrit.CriteriaId,
                CriteriaColCode = cCrit.CriteriaCode,
                CriteriaColName = cCrit.CriteriaName,
                AggregatedValue = p.AggregatedValue,
                AggregatedDisplayCode = aggDisplay,
                GeometricStdDev = Math.Round(p.GeometricStdDev, 4),
                IsHighDisagreement = p.IsHighDisagreement,
                ExpertJudgments = judgments
            });
        }

        return new GroupAHPConsensusPreviewViewModel
        {
            HasPreview = true,
            CanAggregate = true,
            SubmittedCount = submitted.Count,
            ConsistentSubmittedCount = validSubmissions.Count,
            TotalAssignedCount = assignments.Count,
            GroupLambdaMax = groupCalc.AhpResult.LambdaMax,
            GroupCI = groupCalc.AhpResult.CIValue,
            GroupRI = groupCalc.AhpResult.RIValue,
            GroupCR = groupCalc.AhpResult.CRValue,
            IsGroupConsistent = groupCalc.AhpResult.IsConsistent,
            MeanGeometricStdDev = Math.Round(groupCalc.MeanGeometricStdDev, 4),
            MaxGeometricStdDev = Math.Round(groupCalc.MaxGeometricStdDev, 4),
            HighDisagreementCount = groupCalc.HighDisagreementCount,
            ConsensusScorePercent = groupCalc.ConsensusScorePercent,
            Weights = criteria.Select((c, idx) => new AHPWeightViewModel
            {
                CriteriaId = c.CriteriaId,
                CriteriaCode = c.CriteriaCode,
                CriteriaName = c.CriteriaName,
                WeightValue = groupCalc.AhpResult.Weights[idx]
            }).ToList(),
            PairConsensus = pairVms
        };
    }

    public static (double DivergenceIndex, double ExtremeJudgmentPercent, string BiasAlertLevel)
        CalculateEvaluatorDivergenceMetrics(
            double[,] expertMatrix,
            double[,] consensusMatrix)
    {
        var n = expertMatrix.GetLength(0);
        if (n < 2 || consensusMatrix.GetLength(0) != n)
        {
            return (0.0, 0.0, "Aligned");
        }

        var pairCount = n * (n - 1) / 2;
        var sumSq = 0.0;
        var extremeCount = 0;

        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var expVal = Math.Max(expertMatrix[i, j], 1e-9);
                var conVal = Math.Max(consensusMatrix[i, j], 1e-9);
                var diff = Math.Log(expVal) - Math.Log(conVal);
                sumSq += diff * diff;

                if (expVal >= 6.9995 || expVal <= 0.1430)
                {
                    extremeCount++;
                }
            }
        }

        var dK = pairCount > 0 ? Math.Sqrt(sumSq / pairCount) : 0.0;
        var extremePct = pairCount > 0
            ? Math.Round(extremeCount * 100.0 / pairCount, 1, MidpointRounding.AwayFromZero)
            : 0.0;

        var alertLevel = dK >= Math.Log(2.5)
            ? "High Divergence"
            : (dK >= Math.Log(1.75) ? "Moderate Divergence" : "Aligned");

        return (Math.Round(dK, 4, MidpointRounding.AwayFromZero), extremePct, alertLevel);
    }

    private void PopulateEvaluatorBiasDiagnostics(
        IReadOnlyList<Criterion> criteria,
        IReadOnlyList<AhpevaluatorAssignment> assignments,
        List<GroupAHPEvaluatorStatusViewModel> assignmentVms,
        Dictionary<int, Dictionary<(int CriteriaRowId, int CriteriaColId), decimal>> compByUser,
        GroupAHPConsensusPreviewViewModel preview)
    {
        if (criteria.Count < 2 || assignmentVms.Count == 0)
        {
            return;
        }

        var vmByUserId = assignmentVms.ToDictionary(v => v.UserId);
        var n = criteria.Count;
        double[,]? consensusMatrix = null;

        if (preview.HasPreview && preview.PairConsensus.Count > 0)
        {
            consensusMatrix = new double[n, n];
            for (var i = 0; i < n; i++)
            {
                consensusMatrix[i, i] = 1.0;
            }

            var indexByCriteriaId = criteria
                .Select((c, idx) => (c.CriteriaId, idx))
                .ToDictionary(x => x.CriteriaId, x => x.idx);

            foreach (var p in preview.PairConsensus)
            {
                if (indexByCriteriaId.TryGetValue(p.CriteriaRowId, out var rIdx) &&
                    indexByCriteriaId.TryGetValue(p.CriteriaColId, out var cIdx) &&
                    p.AggregatedValue > 0)
                {
                    consensusMatrix[rIdx, cIdx] = p.AggregatedValue;
                    consensusMatrix[cIdx, rIdx] = 1.0 / p.AggregatedValue;
                }
            }
        }

        foreach (var assignment in assignments)
        {
            if (!string.Equals(assignment.Status, StatusSubmitted, StringComparison.OrdinalIgnoreCase) ||
                !vmByUserId.TryGetValue(assignment.UserId, out var vm))
            {
                continue;
            }

            if (!compByUser.TryGetValue(assignment.UserId, out var map) ||
                !TryBuildMatrix(criteria, map, out var indMatrix))
            {
                continue;
            }

            if (consensusMatrix != null && preview.Weights.Count == n)
            {
                var (dK, extremePct, alertLevel) =
                    CalculateEvaluatorDivergenceMetrics(indMatrix, consensusMatrix);

                vm.ConsensusDivergenceIndex = dK;
                vm.ExtremeJudgmentPercent = extremePct;
                vm.BiasAlertLevel = alertLevel;

                var indCalc = _calculationService.Calculate(indMatrix);
                var maxIdx = 0;
                var maxAbsShift = -1.0;
                for (var idx = 0; idx < n; idx++)
                {
                    var absShift = Math.Abs(indCalc.Weights[idx] - (double)preview.Weights[idx].WeightValue);
                    if (absShift > maxAbsShift)
                    {
                        maxAbsShift = absShift;
                        maxIdx = idx;
                    }
                }

                var deltaPct = Math.Round(
                    (indCalc.Weights[maxIdx] - (double)preview.Weights[maxIdx].WeightValue) * 100.0,
                    1,
                    MidpointRounding.AwayFromZero);
                var sign = deltaPct >= 0 ? "+" : string.Empty;

                vm.BiasDiagnosticNote =
                    $"RMS log-divergence {dK:0.000}; max weight shift on {criteria[maxIdx].CriteriaCode} ({sign}{deltaPct:0.0}%); extreme scale usage {extremePct:0.0}%.";
            }
            else
            {
                var (_, extremePct, _) = CalculateEvaluatorDivergenceMetrics(indMatrix, indMatrix);
                vm.ExtremeJudgmentPercent = extremePct;
                vm.BiasAlertLevel = "Pending Council";
                vm.BiasDiagnosticNote =
                    $"Extreme scale usage: {extremePct:0.0}%. Waiting for \u2265 2 consistent council submissions.";
            }
        }
    }

    private static string FormatContinuousRatio(double val)
    {
        if (val >= 1.0)
        {
            return val.ToString("0.##", CultureInfo.InvariantCulture);
        }

        var inv = 1.0 / val;
        return $"1/{inv.ToString("0.##", CultureInfo.InvariantCulture)}";
    }

    private static bool TryBuildMatrix(
        IReadOnlyList<Criterion> criteria,
        IReadOnlyDictionary<(int CriteriaRowId, int CriteriaColId), decimal> values,
        out double[,] matrix)
    {
        var n = criteria.Count;
        matrix = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            matrix[i, i] = 1.0;
            for (var j = i + 1; j < n; j++)
            {
                var rId = criteria[i].CriteriaId;
                var cId = criteria[j].CriteriaId;
                if (values.TryGetValue((rId, cId), out var v) && v > 0m)
                {
                    matrix[i, j] = (double)v;
                    matrix[j, i] = 1.0 / (double)v;
                }
                else if (values.TryGetValue((cId, rId), out var rev) && rev > 0m)
                {
                    matrix[i, j] = 1.0 / (double)rev;
                    matrix[j, i] = (double)rev;
                }
                else
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static List<AHPInconsistencySuggestionViewModel> MapSuggestions(
        IReadOnlyList<Criterion> criteria,
        double currentCr,
        IReadOnlyList<AHPCalculationService.AHPInconsistencySuggestion> raw)
    {
        var list = new List<AHPInconsistencySuggestionViewModel>(raw.Count);
        foreach (var s in raw)
        {
            if (s.RowIndex < 0 || s.RowIndex >= criteria.Count || s.ColIndex < 0 || s.ColIndex >= criteria.Count)
            {
                continue;
            }

            var rCrit = criteria[s.RowIndex];
            var cCrit = criteria[s.ColIndex];
            list.Add(new AHPInconsistencySuggestionViewModel
            {
                CriteriaRowId = rCrit.CriteriaId,
                CriteriaRowCode = rCrit.CriteriaCode,
                CriteriaRowName = rCrit.CriteriaName,
                CriteriaColId = cCrit.CriteriaId,
                CriteriaColCode = cCrit.CriteriaCode,
                CriteriaColName = cCrit.CriteriaName,
                CurrentCode = s.CurrentCode,
                CurrentValue = s.CurrentValue,
                IdealRatio = s.IdealRatio,
                SuggestedCode = s.SuggestedCode,
                SuggestedValue = s.SuggestedValue,
                DeviationFactor = s.DeviationFactor,
                ProjectedCR = s.ProjectedCR,
                ProjectedIsConsistent = s.ProjectedIsConsistent,
                Explanation = $"Pair ({rCrit.CriteriaCode} vs {cCrit.CriteriaCode}) deviates {s.DeviationFactor:0.00}× from implied priority ratio (~{s.IdealRatio:0.00}). Changing {s.CurrentCode} → {s.SuggestedCode} lowers CR from {currentCr:0.0000} to {s.ProjectedCR:0.0000}."
            });
        }
        return list;
    }

    private async Task InvalidateConsensusAndTopsisAsync(int batchId)
    {
        var oldComparisons = await _context.AhppairwiseComparisons.Where(x => x.BatchId == batchId).ToListAsync();
        if (oldComparisons.Count > 0) _context.AhppairwiseComparisons.RemoveRange(oldComparisons);

        var oldResult = await _context.Ahpresults.FirstOrDefaultAsync(x => x.BatchId == batchId);
        if (oldResult != null) _context.Ahpresults.Remove(oldResult);

        var oldWeights = await _context.AhpcriteriaWeights.Where(x => x.BatchId == batchId).ToListAsync();
        if (oldWeights.Count > 0) _context.AhpcriteriaWeights.RemoveRange(oldWeights);

        var staleTopsisResults = await _context.TopsisResults.Where(x => x.BatchId == batchId).ToListAsync();
        if (staleTopsisResults.Count > 0) _context.TopsisResults.RemoveRange(staleTopsisResults);

        var staleTopsisIdeals = await _context.TopsisIdealSolutions.Where(x => x.BatchId == batchId).ToListAsync();
        if (staleTopsisIdeals.Count > 0) _context.TopsisIdealSolutions.RemoveRange(staleTopsisIdeals);
    }

    private static void EnsureBatchIsEvaluating(string? status)
    {
        if (!string.Equals(status, BatchStatus.Evaluating.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("Group AHP actions are only allowed while the batch is in Evaluating status.");
        }
    }

    private static decimal ToDecimal(double value)
    {
        return Math.Round(Convert.ToDecimal(value), 6, MidpointRounding.AwayFromZero);
    }

    public static bool IsSchemaMissingException(Exception ex)
    {
        for (var curr = ex; curr != null; curr = curr.InnerException!)
        {
            if (curr is SqlException sqlEx && sqlEx.Number == 208)
            {
                return true;
            }
        }
        return false;
    }
}
