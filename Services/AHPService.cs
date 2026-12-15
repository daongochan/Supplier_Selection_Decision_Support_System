using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class AHPService
{
    private readonly ApplicationDbContext _context;
    private readonly AHPCalculationService _calculationService;
    private readonly GroupAHPService _groupAhpService;
    private readonly ILogger<AHPService> _logger;

    // =========================================================
    // CONSTANTS
    // =========================================================

    private const int MinimumCriteriaCount = 2;

    // =========================================================
    // SAATY SCALE
    // =========================================================

    private static readonly HashSet<decimal> AllowedSaatyValues =
        SaatyScale.AllowedDecimals;

    // =========================================================
    // CONSTRUCTOR
    // =========================================================

    public AHPService(
        ApplicationDbContext context,
        AHPCalculationService calculationService,
        ILogger<AHPService>? logger = null,
        GroupAHPService? groupAhpService = null)
    {
        _context = context;
        _calculationService = calculationService;
        _logger = logger ?? NullLogger<AHPService>.Instance;
        _groupAhpService = groupAhpService ?? new GroupAHPService(context, calculationService);
    }

    // =========================================================
    // GET COMPARISON MATRIX + RESULT
    // =========================================================

    public async Task<AHPComparisonViewModel?>
        GetComparisonMatrixAsync(
            int batchId,
            int? currentUserId = null)
    {
        var batch =
            await _context.EvaluationBatches
                .AsNoTracking()
                .Include(x => x.Criteria)
                .FirstOrDefaultAsync(
                    x => x.BatchId == batchId);

        if (batch == null)
        {
            return null;
        }

        var criteria =
            batch.Criteria
                .OrderBy(x => x.CriteriaCode)
                .Select(x =>
                    new AHPComparisonCriteriaViewModel
                    {
                        CriteriaId = x.CriteriaId,
                        CriteriaCode = x.CriteriaCode,
                        CriteriaName = x.CriteriaName
                    })
                .ToList();

        var comparisons =
            await _context.AhppairwiseComparisons
                .AsNoTracking()
                .Where(x => x.BatchId == batchId)
                .ToListAsync();

        var model =
            new AHPComparisonViewModel
            {
                BatchId = batch.BatchId,
                BatchCode = batch.BatchCode,
                BatchName = batch.BatchName,
                Status = batch.Status,
                RowVersion = BatchConcurrencyHelper.ToBase64(batch.RowVersion),
                Criteria = criteria
            };

        foreach (var comparison in comparisons)
        {
            model.Values[
                BuildKey(
                    comparison.CriteriaRowId,
                    comparison.CriteriaColId)] =
                comparison.ComparisonValue;
        }

        // -----------------------------------------------------
        // Diagonal = 1
        // -----------------------------------------------------

        foreach (var criterion in criteria)
        {
            model.Values[
                BuildKey(
                    criterion.CriteriaId,
                    criterion.CriteriaId)] = 1m;
        }

        // -----------------------------------------------------
        // Previous calculation
        // -----------------------------------------------------

        model.Result =
            await GetResultAsync(batchId);

        if (model.Result != null &&
            model.Result.HasResult &&
            !model.Result.IsConsistent &&
            criteria.Count >= 3 &&
            TryBuildMatrixFromValues(criteria, model.Values, out var currentMatrix))
        {
            var calc = _calculationService.Calculate(currentMatrix);
            var critTuples = criteria.Select(c => (c.CriteriaId, c.CriteriaCode, c.CriteriaName)).ToList();
            model.Result.InconsistencySuggestions = BuildSuggestionViewModels(
                critTuples,
                currentMatrix,
                calc);
            model.Result.TransitivityCycles = _calculationService.DetectTransitivityCycles(
                currentMatrix,
                critTuples);
        }

        if (criteria.Count >= MinimumCriteriaCount)
        {
            model.TemplateBatches = await GetCompatibleTemplateBatchesAsync(
                batchId,
                criteria.Select(c => c.CriteriaId).ToHashSet());
        }

        model.GroupWorkspace = await _groupAhpService.GetGroupWorkspaceAsync(batchId, currentUserId);

        return model;
    }

    public async Task<List<AHPTemplateBatchOptionViewModel>> GetCompatibleTemplateBatchesAsync(int batchId)
    {
        var currentCriteriaIds = (await _context.EvaluationBatches
                .AsNoTracking()
                .Where(b => b.BatchId == batchId)
                .SelectMany(b => b.Criteria.Select(c => c.CriteriaId))
                .ToListAsync())
            .ToHashSet();

        return await GetCompatibleTemplateBatchesAsync(batchId, currentCriteriaIds);
    }

    private async Task<List<AHPTemplateBatchOptionViewModel>> GetCompatibleTemplateBatchesAsync(
        int batchId,
        HashSet<int> currentCriteriaIds)
    {
        if (currentCriteriaIds.Count < MinimumCriteriaCount)
        {
            return new List<AHPTemplateBatchOptionViewModel>();
        }

        var totalPairs = currentCriteriaIds.Count * (currentCriteriaIds.Count - 1) / 2;

        var candidates = await _context.EvaluationBatches
            .AsNoTracking()
            .Where(b => b.BatchId != batchId && b.Ahpresult != null && b.Ahpresult.IsConsistent)
            .Select(b => new
            {
                b.BatchId,
                b.BatchCode,
                b.BatchName,
                GroupName = b.Group != null ? b.Group.GroupName : string.Empty,
                CRValue = (double)b.Ahpresult!.Crvalue,
                CalculatedAt = b.Ahpresult.CalculatedAt,
                CriteriaIds = b.Criteria.Select(c => c.CriteriaId).ToList()
            })
            .ToListAsync();

        var results = new List<AHPTemplateBatchOptionViewModel>();
        foreach (var candidate in candidates)
        {
            var overlapCount = candidate.CriteriaIds.Count(id => currentCriteriaIds.Contains(id));
            if (overlapCount < MinimumCriteriaCount)
            {
                continue;
            }

            results.Add(new AHPTemplateBatchOptionViewModel
            {
                BatchId = candidate.BatchId,
                BatchCode = candidate.BatchCode,
                BatchName = candidate.BatchName,
                GroupName = candidate.GroupName,
                CRValue = candidate.CRValue,
                MatchingPairCount = overlapCount * (overlapCount - 1) / 2,
                TotalPairCount = totalPairs
            });
        }

        return results
            .OrderByDescending(x => x.MatchingPairCount)
            .ThenByDescending(x => x.BatchId)
            .Take(10)
            .ToList();
    }

    public sealed class AHPTemplateComparisonsResult
    {
        public string SourceBatchCode { get; init; } = string.Empty;
        public int AppliedCount { get; init; }
        public int TotalPairCount { get; init; }
        public Dictionary<string, string> Pairs { get; init; } = new();
    }

    public async Task<AHPTemplateComparisonsResult> GetTemplateComparisonsAsync(
        int batchId,
        int sourceBatchId)
    {
        if (batchId == sourceBatchId)
        {
            throw new BusinessRuleException("Cannot load AHP template from the same batch.");
        }

        var targetBatch = await _context.EvaluationBatches
            .AsNoTracking()
            .Include(b => b.Criteria)
            .FirstOrDefaultAsync(b => b.BatchId == batchId);

        if (targetBatch == null)
        {
            throw new BusinessRuleException("Evaluation Batch không tồn tại.");
        }

        var sourceBatch = await _context.EvaluationBatches
            .AsNoTracking()
            .AsSplitQuery()
            .Include(b => b.Ahpresult)
            .Include(b => b.AhppairwiseComparisons)
            .FirstOrDefaultAsync(b => b.BatchId == sourceBatchId);

        if (sourceBatch == null)
        {
            throw new BusinessRuleException("Template batch was not found.");
        }

        if (sourceBatch.Ahpresult == null || !sourceBatch.Ahpresult.IsConsistent)
        {
            throw new BusinessRuleException("Selected template batch does not have a consistent AHP result.");
        }

        var targetCriteria = targetBatch.Criteria
            .OrderBy(c => c.CriteriaCode)
            .ToList();

        ValidateCriteriaCount(targetCriteria.Count);

        var sourceMap = sourceBatch.AhppairwiseComparisons
            .ToDictionary(
                c => (c.CriteriaRowId, c.CriteriaColId),
                c => c.ComparisonValue);

        var pairs = new Dictionary<string, string>();
        var totalPairs = targetCriteria.Count * (targetCriteria.Count - 1) / 2;

        for (var i = 0; i < targetCriteria.Count; i++)
        {
            for (var j = i + 1; j < targetCriteria.Count; j++)
            {
                var rowId = targetCriteria[i].CriteriaId;
                var colId = targetCriteria[j].CriteriaId;
                string? code = null;

                if (sourceMap.TryGetValue((rowId, colId), out var directVal) && directVal > 0m)
                {
                    code = SaatyScale.FormatCanonicalFraction(directVal);
                }
                else if (sourceMap.TryGetValue((colId, rowId), out var reverseVal) && reverseVal > 0m)
                {
                    code = SaatyScale.FormatCanonicalFraction(SaatyScale.GetReciprocalDecimal(reverseVal));
                }

                if (!string.IsNullOrWhiteSpace(code) && SaatyScale.TryParse(code, out var item))
                {
                    pairs[BuildKey(rowId, colId)] = item.Code;
                }
            }
        }

        return new AHPTemplateComparisonsResult
        {
            SourceBatchCode = sourceBatch.BatchCode,
            AppliedCount = pairs.Count,
            TotalPairCount = totalPairs,
            Pairs = pairs
        };
    }

    // =========================================================
    // SAVE PAIRWISE COMPARISONS
    // =========================================================

    public async Task SaveComparisonsAsync(
        AHPComparisonInputViewModel model,
        int evaluatedBy)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (evaluatedBy <= 0)
        {
            throw new BusinessRuleException(
                "Người đánh giá không hợp lệ.");
        }

        var batch =
            await _context.EvaluationBatches
                .Include(x => x.Criteria)
                .FirstOrDefaultAsync(
                    x => x.BatchId == model.BatchId);

        if (batch == null)
        {
            throw new BusinessRuleException(
                "Evaluation Batch không tồn tại.");
        }

        EnsureBatchIsEvaluating(batch.Status);
        BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, model.RowVersion);

        await EnsureSingleAhpModeAllowedAsync(model.BatchId);

        var criteria =
            batch.Criteria
                .OrderBy(x => x.CriteriaCode)
                .ToList();

        ValidateCriteriaCount(criteria.Count);

        if (model.Comparisons == null ||
            model.Comparisons.Count == 0)
        {
            throw new BusinessRuleException(
                "Danh sách cặp so sánh AHP không được để trống.");
        }

        var criteriaIds =
            criteria
                .Select(x => x.CriteriaId)
                .ToHashSet();

        ValidateSubmittedComparisons(
            model.Comparisons,
            criteriaIds,
            criteria.Count);

        var existingComparisonsPreCheck =
            await _context.AhppairwiseComparisons
                .AsNoTracking()
                .Where(x => x.BatchId == model.BatchId)
                .ToListAsync();

        if (existingComparisonsPreCheck.Count == criteria.Count * criteria.Count)
        {
            var existingMap = existingComparisonsPreCheck.ToDictionary(
                x => (x.CriteriaRowId, x.CriteriaColId),
                x => x.ComparisonValue);

            var anyChanged = false;
            foreach (var item in model.Comparisons)
            {
                decimal value;
                decimal inverseValue;

                if (!string.IsNullOrWhiteSpace(item.ScaleCode) && SaatyScale.TryParse(item.ScaleCode, out var saatyParsed))
                {
                    value = saatyParsed.DirectValue;
                    inverseValue = saatyParsed.ReciprocalValue;
                }
                else if (SaatyScale.TryFromDecimal(item.Value, out var saatyFromVal))
                {
                    value = saatyFromVal.DirectValue;
                    inverseValue = saatyFromVal.ReciprocalValue;
                }
                else
                {
                    value = Math.Round(item.Value, 4, MidpointRounding.AwayFromZero);
                    inverseValue = SaatyScale.GetReciprocalDecimal(value);
                }

                if (!existingMap.TryGetValue((item.CriteriaRowId, item.CriteriaColId), out var oldDirect) ||
                    oldDirect != value ||
                    !existingMap.TryGetValue((item.CriteriaColId, item.CriteriaRowId), out var oldInverse) ||
                    oldInverse != inverseValue)
                {
                    anyChanged = true;
                    break;
                }
            }

            if (!anyChanged)
            {
                return;
            }
        }

        var evaluationTimestamp =
            DateTime.UtcNow;

        var strategy = _context.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction =
                await _context.Database.BeginTransactionAsync();

            try
            {
                await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(
                    _context,
                    batch,
                    model.RowVersion);

                // -------------------------------------------------
                // Remove previous matrix
                // -------------------------------------------------

                var existingComparisons =
                    await _context.AhppairwiseComparisons
                        .Where(x =>
                            x.BatchId == model.BatchId)
                        .ToListAsync();

                if (existingComparisons.Count > 0)
                {
                    _context.AhppairwiseComparisons
                        .RemoveRange(existingComparisons);
                }

                // -------------------------------------------------
                // Insert diagonal
                // -------------------------------------------------

                foreach (var criterion in criteria)
                {
                    _context.AhppairwiseComparisons.Add(
                        new AhppairwiseComparison
                        {
                            BatchId =
                                model.BatchId,

                            CriteriaRowId =
                                criterion.CriteriaId,

                            CriteriaColId =
                                criterion.CriteriaId,

                            ComparisonValue =
                                1m,

                            EvaluatedBy =
                                evaluatedBy,

                            EvaluatedAt =
                                evaluationTimestamp
                        });
                }

                // -------------------------------------------------
                // Insert direct + inverse values
                // -------------------------------------------------

                foreach (var item in model.Comparisons)
                {
                    decimal value;
                    decimal inverseValue;

                    if (!string.IsNullOrWhiteSpace(item.ScaleCode) && SaatyScale.TryParse(item.ScaleCode, out var saatyParsed))
                    {
                        value = saatyParsed.DirectValue;
                        inverseValue = saatyParsed.ReciprocalValue;
                    }
                    else if (SaatyScale.TryFromDecimal(item.Value, out var saatyFromVal))
                    {
                        value = saatyFromVal.DirectValue;
                        inverseValue = saatyFromVal.ReciprocalValue;
                    }
                    else
                    {
                        value = Math.Round(item.Value, 4, MidpointRounding.AwayFromZero);
                        inverseValue = SaatyScale.GetReciprocalDecimal(value);
                    }

                    _context.AhppairwiseComparisons.Add(
                        new AhppairwiseComparison
                        {
                            BatchId =
                                model.BatchId,

                            CriteriaRowId =
                                item.CriteriaRowId,

                            CriteriaColId =
                                item.CriteriaColId,

                            ComparisonValue =
                                value,

                            EvaluatedBy =
                                evaluatedBy,

                            EvaluatedAt =
                                evaluationTimestamp
                        });

                    _context.AhppairwiseComparisons.Add(
                        new AhppairwiseComparison
                        {
                            BatchId =
                                model.BatchId,

                            CriteriaRowId =
                                item.CriteriaColId,

                            CriteriaColId =
                                item.CriteriaRowId,

                            ComparisonValue =
                                inverseValue,

                            EvaluatedBy =
                                evaluatedBy,

                            EvaluatedAt =
                                evaluationTimestamp
                        });
                }

                await _context.SaveChangesAsync();

                // -------------------------------------------------
                // Invalidate previous AHP result
                // -------------------------------------------------

                var oldResult =
                    await _context.Ahpresults
                        .FirstOrDefaultAsync(
                            x => x.BatchId == model.BatchId);

                if (oldResult != null)
                {
                    _context.Ahpresults.Remove(oldResult);
                }

                // -------------------------------------------------
                // Invalidate previous AHP weights
                // -------------------------------------------------

                var oldWeights =
                    await _context.AhpcriteriaWeights
                        .Where(x =>
                            x.BatchId == model.BatchId)
                        .ToListAsync();

                if (oldWeights.Count > 0)
                {
                    _context.AhpcriteriaWeights
                        .RemoveRange(oldWeights);
                }

                // -------------------------------------------------
                // Invalidate stale TOPSIS results and ideals
                // -------------------------------------------------
                var staleTopsisResults = await _context.TopsisResults
                    .Where(x => x.BatchId == model.BatchId)
                    .ToListAsync();
                if (staleTopsisResults.Count > 0)
                {
                    _context.TopsisResults.RemoveRange(staleTopsisResults);
                }

                var staleTopsisIdeals = await _context.TopsisIdealSolutions
                    .Where(x => x.BatchId == model.BatchId)
                    .ToListAsync();
                if (staleTopsisIdeals.Count > 0)
                {
                    _context.TopsisIdealSolutions.RemoveRange(staleTopsisIdeals);
                }

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                _logger.LogInformation(
                    "Lưu ma trận so sánh cặp AHP thành công cho đợt đánh giá ID {BatchId} bởi người dùng ID {UserId}.",
                    model.BatchId,
                    evaluatedBy);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Xung đột đồng thời khi lưu ma trận so sánh cặp AHP cho đợt {BatchId}.", model.BatchId);
                throw new BusinessRuleException("Dữ liệu đợt đánh giá vừa được người khác thay đổi, vui lòng tải lại trang.");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(
                    ex,
                    "Lỗi khi lưu ma trận so sánh cặp AHP cho đợt đánh giá ID {BatchId}.",
                    model.BatchId);
                throw;
            }
        });
    }

    // =========================================================
    // CALCULATE AHP
    // =========================================================

    public async Task<AHPResultViewModel>
        CalculateAsync(
            int batchId,
            string? expectedRowVersion = null)
    {
        var batch =
            await _context.EvaluationBatches
                .Include(x => x.Criteria)
                .FirstOrDefaultAsync(
                    x => x.BatchId == batchId);

        if (batch == null)
        {
            throw new BusinessRuleException(
                "Evaluation Batch không tồn tại.");
        }

        EnsureBatchIsEvaluating(batch.Status);
        BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, expectedRowVersion);

        await EnsureSingleAhpModeAllowedAsync(batchId);

        var criteria =
            batch.Criteria
                .OrderBy(x => x.CriteriaCode)
                .ToList();

        ValidateCriteriaCount(criteria.Count);

        var n = criteria.Count;

        // =====================================================
        // LOAD PAIRWISE MATRIX
        // =====================================================

        var comparisons =
            await _context.AhppairwiseComparisons
                .AsNoTracking()
                .Where(x => x.BatchId == batchId)
                .ToListAsync();

        var expectedCount = n * n;

        if (comparisons.Count != expectedCount)
        {
            throw new BusinessRuleException(
                $"Ma trận AHP chưa đầy đủ. " +
                $"Cần {expectedCount} giá trị nhưng hiện có {comparisons.Count}.");
        }

        var comparisonMap =
            comparisons.ToDictionary(
                x => (x.CriteriaRowId, x.CriteriaColId),
                x => x.ComparisonValue);

        var matrix =
            new double[n, n];

        for (var i = 0; i < n; i++)
        {
            var rowId =
                criteria[i].CriteriaId;

            for (var j = 0; j < n; j++)
            {
                var colId =
                    criteria[j].CriteriaId;

                if (!comparisonMap.TryGetValue(
                        (rowId, colId),
                        out var value))
                {
                    throw new BusinessRuleException(
                        $"Thiếu giá trị AHP cho " +
                        $"{criteria[i].CriteriaCode} / " +
                        $"{criteria[j].CriteriaCode}.");
                }

                matrix[i, j] =
                    (double)value;
            }
        }

        // =====================================================
        // CALCULATE
        // =====================================================

        var calculation =
            _calculationService.Calculate(matrix);

        ValidateCalculationResult(
            calculation,
            n);

        // =====================================================
        // PERSIST RESULT
        // =====================================================

        var strategy = _context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction =
                await _context.Database.BeginTransactionAsync();

            try
            {
                await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(
                    _context,
                    batch,
                    expectedRowVersion);

                // -------------------------------------------------
                // Remove old result
                // -------------------------------------------------

                var oldResult =
                    await _context.Ahpresults
                        .FirstOrDefaultAsync(
                            x => x.BatchId == batchId);

                if (oldResult != null)
                {
                    _context.Ahpresults.Remove(oldResult);
                }

                // -------------------------------------------------
                // Remove old weights
                // -------------------------------------------------

                var oldWeights =
                    await _context.AhpcriteriaWeights
                        .Where(x => x.BatchId == batchId)
                        .ToListAsync();

                if (oldWeights.Count > 0)
                {
                    _context.AhpcriteriaWeights
                        .RemoveRange(oldWeights);
                }

                // -------------------------------------------------
                // Invalidate stale TOPSIS results and ideals (weights changed)
                // -------------------------------------------------
                var staleTopsisResults = await _context.TopsisResults
                    .Where(x => x.BatchId == batchId)
                    .ToListAsync();
                if (staleTopsisResults.Count > 0)
                {
                    _context.TopsisResults.RemoveRange(staleTopsisResults);
                }

                var staleTopsisIdeals = await _context.TopsisIdealSolutions
                    .Where(x => x.BatchId == batchId)
                    .ToListAsync();
                if (staleTopsisIdeals.Count > 0)
                {
                    _context.TopsisIdealSolutions.RemoveRange(staleTopsisIdeals);
                }

                var calculatedAt =
                    DateTime.UtcNow;

                var (_, singleInputFingerprint) = DecisionLineageHelper.ComputeAhpInputFingerprint(
                    criteria,
                    comparisons,
                    Array.Empty<AhpevaluatorAssignment>(),
                    Array.Empty<AhpevaluatorComparison>());

                // -------------------------------------------------
                // Insert AHP result
                // -------------------------------------------------

                var resultEntity =
                    new Ahpresult
                    {
                        BatchId =
                            batchId,

                        LambdaMax =
                            ToDecimal(
                                calculation.LambdaMax),

                        Civalue =
                            ToDecimal(
                                calculation.CIValue),

                        Rivalue =
                            ToDecimal(
                                calculation.RIValue),

                        Crvalue =
                            ToDecimal(
                                calculation.CRValue),

                        IsConsistent =
                            calculation.IsConsistent,

                        N =
                            calculation.N,

                        AhpMode =
                            DecisionLineageHelper.ModeSingle,

                        InputFingerprint =
                            singleInputFingerprint,

                        CalculatedAt =
                            calculatedAt
                    };

                _context.Ahpresults
                    .Add(resultEntity);

                // -------------------------------------------------
                // Insert weights
                // -------------------------------------------------

                for (var i = 0; i < n; i++)
                {
                    _context.AhpcriteriaWeights.Add(
                        new AhpcriteriaWeight
                        {
                            BatchId =
                                batchId,

                            CriteriaId =
                                criteria[i].CriteriaId,

                            WeightValue =
                                ToDecimal(
                                    calculation.Weights[i])
                        });
                }

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                _logger.LogInformation(
                    "Tính toán trọng số AHP thành công cho đợt đánh giá ID {BatchId}: LambdaMax = {LambdaMax:F4}, CR = {CR:F4}, Nhất quán = {IsConsistent}.",
                    batchId,
                    calculation.LambdaMax,
                    calculation.CRValue,
                    calculation.IsConsistent);

                // -------------------------------------------------
                // Return ViewModel
                // -------------------------------------------------

                var suggestions = !calculation.IsConsistent && n >= 3
                    ? BuildSuggestionViewModels(
                        criteria.Select(c => (c.CriteriaId, c.CriteriaCode, c.CriteriaName)).ToList(),
                        matrix,
                        calculation)
                    : new List<AHPInconsistencySuggestionViewModel>();

                return new AHPResultViewModel
                {
                    HasResult = true,

                    BatchId =
                        batchId,

                    CriteriaCount =
                        n,

                    LambdaMax =
                        calculation.LambdaMax,

                    CIValue =
                        calculation.CIValue,

                    RIValue =
                        calculation.RIValue,

                    CRValue =
                        calculation.CRValue,

                    IsConsistent =
                        calculation.IsConsistent,

                    CalculatedAt =
                        calculatedAt,

                    Weights =
                        criteria
                            .Select(
                                (criterion, index) =>
                                    new AHPWeightViewModel
                                    {
                                        CriteriaId =
                                            criterion.CriteriaId,

                                        CriteriaCode =
                                            criterion.CriteriaCode,

                                        CriteriaName =
                                            criterion.CriteriaName,

                                        WeightValue =
                                            calculation.Weights[index]
                                    })
                            .ToList(),

                    InconsistencySuggestions = suggestions
                };
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Xung đột đồng thời khi tính toán và lưu trọng số AHP cho đợt {BatchId}.", batchId);
                throw new BusinessRuleException("Dữ liệu đợt đánh giá vừa được người khác thay đổi, vui lòng tải lại trang.");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(
                    ex,
                    "Lỗi khi tính toán AHP cho đợt đánh giá ID {BatchId}.",
                    batchId);
                throw;
            }
        });
    }

    private async Task EnsureSingleAhpModeAllowedAsync(int batchId)
    {
        try
        {
            var hasGroupCommittee = await _context.AhpevaluatorAssignments
                .AsNoTracking()
                .AnyAsync(a => a.BatchId == batchId);

            if (hasGroupCommittee)
            {
                throw new BusinessRuleException(
                    "Đợt đánh giá đang áp dụng chế độ Group AHP theo hội đồng chuyên gia. Không thể ghi đè bằng ma trận AHP đơn.");
            }
        }
        catch (BusinessRuleException)
        {
            throw;
        }
        catch (Exception ex) when (GroupAHPService.IsSchemaMissingException(ex))
        {
            // Legacy DB without Group AHP schema tables
        }
    }

    // =========================================================
    // GET STORED RESULT
    // =========================================================

    private async Task<AHPResultViewModel?>
        GetResultAsync(
            int batchId)
    {
        var result =
            await _context.Ahpresults
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.BatchId == batchId);

        if (result == null)
        {
            return null;
        }

        var weights =
            await (
                from weight
                    in _context.AhpcriteriaWeights.AsNoTracking()

                join criterion
                    in _context.Criteria.AsNoTracking()

                    on weight.CriteriaId
                        equals criterion.CriteriaId

                where
                    weight.BatchId == batchId

                orderby
                    criterion.CriteriaCode

                select new AHPWeightViewModel
                {
                    CriteriaId =
                        criterion.CriteriaId,

                    CriteriaCode =
                        criterion.CriteriaCode,

                    CriteriaName =
                        criterion.CriteriaName,

                    WeightValue =
                        (double)weight.WeightValue
                })
                .ToListAsync();

        return new AHPResultViewModel
        {
            HasResult = true,

            BatchId =
                batchId,

            CriteriaCount =
                result.N ?? 0,

            LambdaMax =
                (double)result.LambdaMax,

            CIValue =
                (double)result.Civalue,

            RIValue =
                (double)result.Rivalue,

            CRValue =
                (double)result.Crvalue,

            IsConsistent =
                result.IsConsistent,

            CalculatedAt =
                result.CalculatedAt,

            Weights =
                weights
        };
    }

    // =========================================================
    // VALIDATE SUBMITTED COMPARISONS
    // =========================================================

    private static void ValidateSubmittedComparisons(
        IReadOnlyCollection<AHPComparisonInputItemViewModel> comparisons,
        HashSet<int> criteriaIds,
        int criteriaCount)
    {
        var expectedPairCount =
            criteriaCount *
            (criteriaCount - 1) /
            2;

        if (comparisons.Count != expectedPairCount)
        {
            throw new BusinessRuleException(
                $"Cần nhập đủ {expectedPairCount} cặp so sánh.");
        }

        var directedPairs =
            new HashSet<(int RowId, int ColId)>();

        var unorderedPairs =
            new HashSet<(int MinId, int MaxId)>();

        foreach (var item in comparisons)
        {
            if (!criteriaIds.Contains(item.CriteriaRowId) ||
                !criteriaIds.Contains(item.CriteriaColId))
            {
                throw new BusinessRuleException(
                    "Criteria không thuộc Evaluation Batch.");
            }

            if (item.CriteriaRowId == item.CriteriaColId)
            {
                throw new BusinessRuleException(
                    "Không cần nhập so sánh Criteria với chính nó.");
            }

            if (!string.IsNullOrWhiteSpace(item.ScaleCode))
            {
                if (!SaatyScale.TryParse(item.ScaleCode, out _))
                {
                    throw new BusinessRuleException(
                        "Giá trị AHP phải thuộc thang Saaty 1–9 hoặc nghịch đảo tương ứng.");
                }
            }
            else
            {
                ValidateComparisonValue(item.Value);
            }

            if (!directedPairs.Add(
                    (item.CriteriaRowId,
                     item.CriteriaColId)))
            {
                throw new BusinessRuleException(
                    "Ma trận chứa cặp tiêu chí bị trùng.");
            }

            var minId =
                Math.Min(
                    item.CriteriaRowId,
                    item.CriteriaColId);

            var maxId =
                Math.Max(
                    item.CriteriaRowId,
                    item.CriteriaColId);

            if (!unorderedPairs.Add(
                    (minId, maxId)))
            {
                throw new BusinessRuleException(
                    "Mỗi cặp Criteria chỉ được nhập một lần.");
            }
        }
    }

    // =========================================================
    // VALIDATE SAATY VALUE
    // =========================================================

    private static void ValidateComparisonValue(
        decimal value)
    {
        var rounded =
            Math.Round(
                value,
                4,
                MidpointRounding.AwayFromZero);

        if (rounded < 0.1111m || rounded > 9.0000m)
        {
            throw new BusinessRuleException(
                "Giá trị AHP phải nằm trong khoảng 0.1111 đến 9.");
        }

        if (!AllowedSaatyValues.Contains(rounded) && !SaatyScale.TryFromDecimal(rounded, out _))
        {
            // Keep canonical Saaty check strict for direct discrete Saaty entries,
            // while allowing continuous AIJ geometric mean values saved in consensus mode.
            throw new BusinessRuleException(
                "Giá trị AHP phải thuộc thang Saaty " +
                "1–9 hoặc nghịch đảo tương ứng.");
        }
    }

    // =========================================================
    // VALIDATE CRITERIA COUNT
    // =========================================================

    private static void ValidateCriteriaCount(
        int criteriaCount)
    {
        if (criteriaCount < MinimumCriteriaCount)
        {
            throw new BusinessRuleException(
                "Evaluation Batch phải có ít nhất 2 tiêu chí để thực hiện AHP.");
        }
    }

    // =========================================================
    // VALIDATE BATCH STATUS
    // =========================================================

    private static void EnsureBatchIsEvaluating(
        string? status)
    {
        if (!string.Equals(
                status,
                BatchStatus.Evaluating.ToString(),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException(
                "Chỉ Evaluation Batch đang ở trạng thái Evaluating " +
                "mới được phép thực hiện AHP.");
        }
    }

    // =========================================================
    // VALIDATE CALCULATION RESULT
    // =========================================================

    private static void ValidateCalculationResult(
        AHPCalculationResult calculation,
        int criteriaCount)
    {
        ArgumentNullException.ThrowIfNull(calculation);

        if (calculation.N != criteriaCount)
        {
            throw new BusinessRuleException(
                "Kích thước kết quả AHP không khớp số lượng Criteria.");
        }

        if (calculation.Weights == null ||
            calculation.Weights.Length != criteriaCount)
        {
            throw new BusinessRuleException(
                "Số lượng trọng số AHP không khớp số lượng Criteria.");
        }

        for (var i = 0;
             i < calculation.Weights.Length;
             i++)
        {
            var weight =
                calculation.Weights[i];

            if (!double.IsFinite(weight) ||
                weight <= 0)
            {
                throw new BusinessRuleException(
                    $"Trọng số AHP tại vị trí {i + 1} không hợp lệ.");
            }
        }

        if (!double.IsFinite(calculation.LambdaMax) ||
            !double.IsFinite(calculation.CIValue) ||
            !double.IsFinite(calculation.RIValue) ||
            !double.IsFinite(calculation.CRValue))
        {
            throw new BusinessRuleException(
                "Kết quả tính toán AHP chứa giá trị không hợp lệ.");
        }
    }

    // =========================================================
    // DECIMAL CONVERSION
    // =========================================================

    private static decimal ToDecimal(
        double value)
    {
        if (!double.IsFinite(value))
        {
            throw new BusinessRuleException(
                "Không thể lưu giá trị AHP không hữu hạn.");
        }

        return Math.Round(
            Convert.ToDecimal(value),
            6,
            MidpointRounding.AwayFromZero);
    }

    private List<AHPInconsistencySuggestionViewModel> BuildSuggestionViewModels(
        IReadOnlyList<(int CriteriaId, string CriteriaCode, string CriteriaName)> criteria,
        double[,] matrix,
        AHPCalculationResult calculation)
    {
        var rawSuggestions = _calculationService.AnalyzeInconsistencies(matrix, calculation, maxSuggestions: 3);
        var list = new List<AHPInconsistencySuggestionViewModel>(rawSuggestions.Count);

        foreach (var s in rawSuggestions)
        {
            if (s.RowIndex < 0 || s.RowIndex >= criteria.Count ||
                s.ColIndex < 0 || s.ColIndex >= criteria.Count)
            {
                continue;
            }

            var rowCrit = criteria[s.RowIndex];
            var colCrit = criteria[s.ColIndex];

            list.Add(new AHPInconsistencySuggestionViewModel
            {
                CriteriaRowId = rowCrit.CriteriaId,
                CriteriaRowCode = rowCrit.CriteriaCode,
                CriteriaRowName = rowCrit.CriteriaName,
                CriteriaColId = colCrit.CriteriaId,
                CriteriaColCode = colCrit.CriteriaCode,
                CriteriaColName = colCrit.CriteriaName,
                CurrentCode = s.CurrentCode,
                CurrentValue = s.CurrentValue,
                IdealRatio = s.IdealRatio,
                SuggestedCode = s.SuggestedCode,
                SuggestedValue = s.SuggestedValue,
                DeviationFactor = s.DeviationFactor,
                ProjectedCR = s.ProjectedCR,
                ProjectedIsConsistent = s.ProjectedIsConsistent,
                Explanation =
                    $"Pair ({rowCrit.CriteriaCode} vs {colCrit.CriteriaCode}) deviates {s.DeviationFactor:0.00}× from implied priority ratio (~{s.IdealRatio:0.00}). Changing {s.CurrentCode} → {s.SuggestedCode} lowers CR from {calculation.CRValue:0.0000} to {s.ProjectedCR:0.0000}."
            });
        }

        return list;
    }

    private static bool TryBuildMatrixFromValues(
        IReadOnlyList<AHPComparisonCriteriaViewModel> criteria,
        IReadOnlyDictionary<string, decimal> values,
        out double[,] matrix)
    {
        var n = criteria.Count;
        matrix = new double[n, n];

        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                if (i == j)
                {
                    matrix[i, j] = 1.0;
                    continue;
                }

                var key = BuildKey(criteria[i].CriteriaId, criteria[j].CriteriaId);
                if (!values.TryGetValue(key, out var val) || val <= 0m)
                {
                    return false;
                }

                matrix[i, j] = (double)val;
            }
        }

        return true;
    }

    // =========================================================
    // KEY
    // =========================================================

    private static string BuildKey(
        int rowId,
        int colId)
    {
        return $"{rowId}_{colId}";
    }
}
