using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class SupplierService
{
    private readonly ApplicationDbContext _context;
    private readonly SupplierRiskScoringService _riskScoringService;


    private static readonly int[] AllowedPageSizes =
    {
        10,
        20,
        50
    };


    public SupplierService(
        ApplicationDbContext context,
        SupplierRiskScoringService? riskScoringService = null)
    {
        _context = context;
        _riskScoringService = riskScoringService ?? new SupplierRiskScoringService();
    }


    // =========================================================
    // GET ALL
    // =========================================================
    /*
     * Giữ lại phương thức này cho các nghiệp vụ cần toàn bộ
     * Supplier, ví dụ dropdown hoặc lookup.
     *
     * Không dùng phương thức này cho màn hình danh sách.
     */

    public async Task<List<Supplier>> GetAllAsync()
    {
        return await _context.Suppliers
            .AsNoTracking()
            .OrderBy(
                x =>
                    x.SupplierCode)
            .ToListAsync();
    }


    // =========================================================
    // KPI METRICS SUMMARY
    // =========================================================

    public async Task<(int Total, int Active, int Inactive, int TotalGroups)> GetKpiSummaryAsync()
    {
        var total = await _context.Suppliers.CountAsync();
        var active = await _context.Suppliers.CountAsync(s => s.Status == EntityStatus.Active);
        var inactive = await _context.Suppliers.CountAsync(s => s.Status == EntityStatus.Inactive);
        var totalGroups = await _context.ProductGroups.CountAsync(g => g.Status == EntityStatus.Active);

        return (total, active, inactive, totalGroups);
    }


    // =========================================================
    // ACTIVE PRODUCT GROUPS FOR FILTER DROPDOWN
    // =========================================================

    public async Task<List<ProductGroup>> GetActiveGroupsAsync()
    {
        return await _context.ProductGroups
            .AsNoTracking()
            .Where(x => x.Status == EntityStatus.Active)
            .OrderBy(x => x.GroupName)
            .ToListAsync();
    }


    // =========================================================
    // SEARCH + PAGINATION
    // =========================================================

    public async Task<PagedResult<Supplier>> SearchAsync(
        string? keyword,
        string? status,
        int? groupId = null,
        int pageNumber = 1,
        int pageSize = 10)
    {
        // =====================================================
        // NORMALIZE PAGINATION
        // =====================================================

        pageNumber =
            Math.Max(
                pageNumber,
                1);


        if (!AllowedPageSizes.Contains(
                pageSize))
        {
            pageSize = 10;
        }


        // =====================================================
        // BASE QUERY
        // =====================================================

        var query =
            _context.Suppliers
                .AsNoTracking()
                .Include(x => x.Groups)
                .AsQueryable();


        // =====================================================
        // SEARCH
        // =====================================================

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            keyword =
                keyword.Trim();


            query =
                query.Where(
                    x =>
                        x.SupplierCode.Contains(
                            keyword)

                        ||

                        x.SupplierName.Contains(
                            keyword)

                        ||

                        (
                            x.ContactPerson != null
                            &&
                            x.ContactPerson.Contains(
                                keyword)
                        )

                        ||

                        (
                            x.Phone != null
                            &&
                            x.Phone.Contains(
                                keyword)
                        )

                        ||

                        (
                            x.Email != null
                            &&
                            x.Email.Contains(
                                keyword)
                        )

                        ||

                        (
                            x.BusinessField != null
                            &&
                            x.BusinessField.Contains(
                                keyword)
                        ));
        }


        // =====================================================
        // STATUS
        // =====================================================

        if (
            !string.IsNullOrWhiteSpace(status)
            &&
            status != "All")
        {
            query =
                query.Where(
                    x =>
                        x.Status ==
                        status);
        }


        // =====================================================
        // GROUP
        // =====================================================

        if (groupId.HasValue && groupId.Value > 0)
        {
            query =
                query.Where(
                    x =>
                        x.Groups.Any(
                            g =>
                                g.GroupId == groupId.Value));
        }


        // =====================================================
        // TOTAL COUNT
        // =====================================================

        var totalCount =
            await query.CountAsync();


        // =====================================================
        // TOTAL PAGES
        // =====================================================

        var totalPages =
            totalCount == 0
                ? 0
                : (int)Math.Ceiling(
                    totalCount /
                    (double)pageSize);


        // =====================================================
        // PAGE OVERFLOW
        // =====================================================
        /*
         * Nếu người dùng đang ở page 10 nhưng sau khi filter
         * chỉ còn 2 page thì đưa họ về page cuối cùng.
         */

        if (
            totalPages > 0
            &&
            pageNumber > totalPages)
        {
            pageNumber =
                totalPages;
        }
        else if (totalPages == 0)
        {
            pageNumber = 1;
        }


        // =====================================================
        // DATA
        // =====================================================

        var skipLong = ((long)pageNumber - 1L) * pageSize;
        var skip = (int)Math.Clamp(skipLong, 0L, int.MaxValue);

        var items = totalCount == 0
            ? new List<Supplier>()
            : await query
                .OrderBy(
                    x =>
                        x.SupplierCode)
                .ThenBy(
                    x =>
                        x.SupplierId)
                .Skip(
                    skip)
                .Take(
                    pageSize)
                .ToListAsync();


        // =====================================================
        // RESULT
        // =====================================================

        return new PagedResult<Supplier>
        {
            Items =
                items,

            PageNumber =
                pageNumber,

            PageSize =
                pageSize,

            TotalCount =
                totalCount,

            TotalPages =
                totalPages
        };
    }


    // =========================================================
    // GET BY ID
    // =========================================================

    public async Task<Supplier?> GetByIdAsync(
        int id)
    {
        return await _context.Suppliers
            .FirstOrDefaultAsync(
                x =>
                    x.SupplierId ==
                    id);
    }


    // =========================================================
    // SUPPLIER CODE EXISTS
    // =========================================================

    public async Task<bool> SupplierCodeExistsAsync(
        string supplierCode,
        int? excludeSupplierId = null)
    {
        var normalizedCode =
            supplierCode.Trim();


        if (
            string.IsNullOrWhiteSpace(
                normalizedCode))
        {
            return false;
        }


        var query =
            _context.Suppliers
                .Where(
                    x =>
                        x.SupplierCode ==
                        normalizedCode);


        if (excludeSupplierId.HasValue)
        {
            query =
                query.Where(
                    x =>
                        x.SupplierId !=
                        excludeSupplierId.Value);
        }


        return await query.AnyAsync();
    }


    // =========================================================
    // CREATE
    // =========================================================

    public async Task CreateAsync(
        Supplier supplier)
    {
        ArgumentNullException.ThrowIfNull(
            supplier);


        supplier.SupplierCode =
            supplier.SupplierCode.Trim();


        supplier.SupplierName =
            supplier.SupplierName.Trim();


        supplier.Status =
            EntityStatus.Active;


        supplier.CreatedAt =
            DateTime.UtcNow;


        supplier.UpdatedAt =
            null;


        if (
            string.IsNullOrWhiteSpace(
                supplier.SupplierCode))
        {
            throw new ArgumentException(
                "Supplier code cannot be empty.",
                nameof(supplier));
        }


        if (
            string.IsNullOrWhiteSpace(
                supplier.SupplierName))
        {
            throw new ArgumentException(
                "Supplier name cannot be empty.",
                nameof(supplier));
        }


        if (
            await SupplierCodeExistsAsync(
                supplier.SupplierCode))
        {
            throw new InvalidOperationException(
                "Supplier code already exists.");
        }


        _context.Suppliers.Add(
            supplier);


        await _context.SaveChangesAsync();
    }


    // =========================================================
    // UPDATE
    // =========================================================

    public async Task UpdateAsync(
        Supplier supplier)
    {
        ArgumentNullException.ThrowIfNull(
            supplier);


        supplier.SupplierCode =
            supplier.SupplierCode.Trim();


        supplier.SupplierName =
            supplier.SupplierName.Trim();


        if (
            string.IsNullOrWhiteSpace(
                supplier.SupplierCode))
        {
            throw new ArgumentException(
                "Supplier code cannot be empty.",
                nameof(supplier));
        }


        if (
            string.IsNullOrWhiteSpace(
                supplier.SupplierName))
        {
            throw new ArgumentException(
                "Supplier name cannot be empty.",
                nameof(supplier));
        }


        if (
            await SupplierCodeExistsAsync(
                supplier.SupplierCode,
                supplier.SupplierId))
        {
            throw new InvalidOperationException(
                "Supplier code already exists.");
        }


        var existingSupplier =
            await _context.Suppliers
                .FirstOrDefaultAsync(
                    x =>
                        x.SupplierId ==
                        supplier.SupplierId);


        if (existingSupplier == null)
        {
            throw new KeyNotFoundException(
                "Supplier not found.");
        }


        existingSupplier.SupplierCode =
            supplier.SupplierCode;


        existingSupplier.SupplierName =
            supplier.SupplierName;


        existingSupplier.Address =
            supplier.Address?.Trim();


        existingSupplier.ContactPerson =
            supplier.ContactPerson?.Trim();


        existingSupplier.Email =
            supplier.Email?.Trim();


        existingSupplier.Phone =
            supplier.Phone?.Trim();


        existingSupplier.TaxCode =
            supplier.TaxCode?.Trim();


        existingSupplier.Website =
            supplier.Website?.Trim();


        existingSupplier.BusinessField =
            supplier.BusinessField?.Trim();


        existingSupplier.PaymentTerms =
            supplier.PaymentTerms?.Trim();


        existingSupplier.UpdatedAt =
            DateTime.UtcNow;


        await _context.SaveChangesAsync();
    }


    // =========================================================
    // TOGGLE STATUS
    // =========================================================

    public async Task<bool> ToggleStatusAsync(
        int id)
    {
        var supplier =
            await _context.Suppliers
                .FirstOrDefaultAsync(
                    x =>
                        x.SupplierId ==
                        id);


        if (supplier == null)
        {
            return false;
        }

        if (string.Equals(supplier.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
        {
            var inEvaluatingBatch = await _context.EvaluationBatches
                .AsNoTracking()
                .AnyAsync(b => b.Status == BatchStatus.Evaluating && b.Suppliers.Any(s => s.SupplierId == id));

            if (inEvaluatingBatch)
            {
                throw new InvalidOperationException(
                    "Cannot deactivate a supplier while it is participating in an Evaluating batch.");
            }
        }


        supplier.Status =
            supplier.Status ==
                EntityStatus.Active

                ? EntityStatus.Inactive

                : EntityStatus.Active;


        supplier.UpdatedAt =
            DateTime.UtcNow;


        await _context.SaveChangesAsync();


        return true;
    }


    // =========================================================
    // SUPPLIER SCORECARD & HISTORICAL PROFILE
    // =========================================================

    public async Task<SupplierScorecardViewModel?> GetScorecardAsync(
        int supplierId)
    {
        var supplier = await _context.Suppliers
            .AsNoTracking()
            .Include(x => x.Groups)
            .FirstOrDefaultAsync(x => x.SupplierId == supplierId);

        if (supplier == null)
        {
            return null;
        }

        var batches = await _context.EvaluationBatches
            .AsNoTracking()
            .AsSplitQuery()
            .Include(b => b.Group)
            .Include(b => b.Suppliers)
            .Include(b => b.Criteria)
            .Include(b => b.TopsisResults)
            .Include(b => b.Approvals)
            .Include(b => b.EvaluationScores)
            .Where(b => b.Suppliers.Any(s => s.SupplierId == supplierId))
            .OrderBy(b => b.CompletedAt ?? b.CreatedAt)
            .ThenBy(b => b.BatchId)
            .ToListAsync();

        var trendPoints = new List<SupplierScorecardTrendPoint>();
        var batchHistory = new List<SupplierBatchHistoryItem>();
        var criterionObs = new Dictionary<int, (Criterion Criterion, List<(decimal SupplierScore, decimal PeerAvg, double NormalizedPercent)> Items)>();

        foreach (var batch in batches)
        {
            var supplierTopsis = batch.TopsisResults
                .FirstOrDefault(r => r.SupplierId == supplierId);

            var latestFinalApproval = batch.Approvals
                .Where(a => a.IsFinal)
                .OrderByDescending(a => a.ApprovalDate)
                .ThenByDescending(a => a.ApprovalId)
                .FirstOrDefault();

            var isWinner = latestFinalApproval != null &&
                           string.Equals(latestFinalApproval.Status, ApprovalStatus.Approved, StringComparison.OrdinalIgnoreCase) &&
                           latestFinalApproval.SelectedSupplierId == supplierId;

            if (supplierTopsis != null)
            {
                trendPoints.Add(new SupplierScorecardTrendPoint
                {
                    BatchId = batch.BatchId,
                    BatchCode = batch.BatchCode,
                    BatchName = batch.BatchName,
                    RecordedAt = batch.CompletedAt ?? batch.CreatedAt,
                    RankNo = supplierTopsis.RankNo,
                    TotalCompetitors = Math.Max(batch.TopsisResults.Count, batch.Suppliers.Count),
                    ClosenessCoefficient = supplierTopsis.ClosenessCoefficient,
                    IsWinner = isWinner
                });
            }

            string outcomeLabel;
            if (isWinner)
            {
                outcomeLabel = "Selected Winner";
            }
            else if (string.Equals(batch.Status, BatchStatus.Cancelled, StringComparison.OrdinalIgnoreCase))
            {
                outcomeLabel = "Cancelled";
            }
            else if (supplierTopsis != null)
            {
                outcomeLabel = $"Ranked #{supplierTopsis.RankNo}";
            }
            else
            {
                outcomeLabel = "In Progress";
            }

            batchHistory.Add(new SupplierBatchHistoryItem
            {
                BatchId = batch.BatchId,
                BatchCode = batch.BatchCode,
                BatchName = batch.BatchName,
                ProductGroupName = batch.Group != null
                    ? $"{batch.Group.GroupCode} — {batch.Group.GroupName}"
                    : "General",
                BatchStatus = batch.Status,
                CreatedAt = batch.CreatedAt,
                CompletedAt = batch.CompletedAt,
                TotalSuppliersInBatch = batch.Suppliers.Count,
                RankNo = supplierTopsis?.RankNo,
                ClosenessCoefficient = supplierTopsis?.ClosenessCoefficient,
                IsFinalWinner = isWinner,
                OutcomeLabel = outcomeLabel
            });

            var criteriaById = batch.Criteria.ToDictionary(c => c.CriteriaId);
            foreach (var supScore in batch.EvaluationScores.Where(s => s.SupplierId == supplierId))
            {
                if (!criteriaById.TryGetValue(supScore.CriteriaId, out var criterion))
                {
                    continue;
                }

                var peerScores = batch.EvaluationScores
                    .Where(s => s.CriteriaId == supScore.CriteriaId)
                    .Select(s => s.ScoreValue)
                    .ToList();

                if (peerScores.Count == 0)
                {
                    continue;
                }

                var peerAvg = peerScores.Average();
                var minVal = peerScores.Min();
                var maxVal = peerScores.Max();
                var isCost = string.Equals(criterion.CriteriaType, CriteriaType.Cost, StringComparison.OrdinalIgnoreCase);

                double normalized;
                if (maxVal > minVal)
                {
                    normalized = isCost
                        ? (double)(maxVal - supScore.ScoreValue) / (double)(maxVal - minVal) * 100.0
                        : (double)(supScore.ScoreValue - minVal) / (double)(maxVal - minVal) * 100.0;
                }
                else
                {
                    normalized = 50.0;
                }

                if (!criterionObs.TryGetValue(criterion.CriteriaId, out var bucket))
                {
                    bucket = (criterion, new List<(decimal, decimal, double)>());
                    criterionObs[criterion.CriteriaId] = bucket;
                }
                else
                {
                    criterionObs[criterion.CriteriaId] = (criterion, bucket.Items);
                }

                criterionObs[criterion.CriteriaId].Items.Add((supScore.ScoreValue, peerAvg, normalized));
            }
        }

        var criterionBenchmarks = new List<SupplierCriterionBenchmark>();
        foreach (var kv in criterionObs.Values)
        {
            var supAvg = Math.Round(kv.Items.Average(x => x.SupplierScore), 4);
            var peerAvg = Math.Round(kv.Items.Average(x => x.PeerAvg), 4);
            var normPct = Math.Round(kv.Items.Average(x => x.NormalizedPercent), 1);
            var isCost = string.Equals(kv.Criterion.CriteriaType, CriteriaType.Cost, StringComparison.OrdinalIgnoreCase);

            double deltaPct;
            if (Math.Abs(peerAvg) > 0.000001m)
            {
                deltaPct = isCost
                    ? (double)(peerAvg - supAvg) / (double)Math.Abs(peerAvg) * 100.0
                    : (double)(supAvg - peerAvg) / (double)Math.Abs(peerAvg) * 100.0;
            }
            else if (supAvg == peerAvg)
            {
                deltaPct = 0.0;
            }
            else
            {
                var sign = supAvg > peerAvg ? 100.0 : -100.0;
                deltaPct = isCost ? -sign : sign;
            }

            deltaPct = Math.Round(deltaPct, 1);
            var standing = deltaPct >= 3.0
                ? "Outperforming"
                : deltaPct <= -3.0
                    ? "Needs Attention"
                    : "On Par";

            criterionBenchmarks.Add(new SupplierCriterionBenchmark
            {
                CriteriaId = kv.Criterion.CriteriaId,
                CriteriaCode = kv.Criterion.CriteriaCode,
                CriteriaName = kv.Criterion.CriteriaName,
                CriteriaType = kv.Criterion.CriteriaType,
                Unit = kv.Criterion.Unit,
                BatchObservations = kv.Items.Count,
                SupplierAverageScore = supAvg,
                PeerAverageScore = peerAvg,
                NormalizedPerformancePercent = normPct,
                DeltaVsPeerPercent = deltaPct,
                Standing = standing
            });
        }

        var rankedCount = trendPoints.Count;
        var approvedWins = batchHistory.Count(x => x.IsFinalWinner);
        decimal? closenessDelta = null;
        var trendDirection = "InsufficientData";

        if (rankedCount >= 2)
        {
            var delta = trendPoints[^1].ClosenessCoefficient - trendPoints[^2].ClosenessCoefficient;
            closenessDelta = Math.Round(delta, 4);
            trendDirection = delta >= 0.015m
                ? "Up"
                : delta <= -0.015m
                    ? "Down"
                    : "Stable";
        }

        var scorecard = new SupplierScorecardViewModel
        {
            SupplierId = supplier.SupplierId,
            SupplierCode = supplier.SupplierCode,
            SupplierName = supplier.SupplierName,
            Status = supplier.Status,
            BusinessField = supplier.BusinessField,
            ContactPerson = supplier.ContactPerson,
            Email = supplier.Email,
            Phone = supplier.Phone,
            Address = supplier.Address,
            TaxCode = supplier.TaxCode,
            Website = supplier.Website,
            PaymentTerms = supplier.PaymentTerms,
            CreatedAt = supplier.CreatedAt,
            UpdatedAt = supplier.UpdatedAt,
            ProductGroups = supplier.Groups
                .OrderBy(g => g.GroupCode)
                .Select(g => $"{g.GroupCode} — {g.GroupName}")
                .ToList(),
            TotalBatchesParticipated = batches.Count,
            RankedBatchCount = rankedCount,
            ApprovedWinsCount = approvedWins,
            WinRatePercent = rankedCount > 0 ? Math.Round(approvedWins * 100.0 / rankedCount, 1) : 0.0,
            AverageRank = rankedCount > 0 ? Math.Round(trendPoints.Average(x => (decimal)x.RankNo), 2) : null,
            AverageCloseness = rankedCount > 0 ? Math.Round(trendPoints.Average(x => x.ClosenessCoefficient), 4) : null,
            LatestCloseness = rankedCount > 0 ? trendPoints[^1].ClosenessCoefficient : null,
            ClosenessDelta = closenessDelta,
            TrendDirection = trendDirection,
            TrendPoints = trendPoints,
            CriterionBenchmarks = criterionBenchmarks
                .OrderByDescending(c => c.NormalizedPerformancePercent)
                .ThenBy(c => c.CriteriaCode)
                .ToList(),
            BatchHistory = batchHistory
                .OrderByDescending(b => b.CreatedAt)
                .ThenByDescending(b => b.BatchId)
                .ToList()
        };

        var postContractList = await new PostContractReviewService(_context)
            .GetReviewsForSupplierAsync(supplierId);
        scorecard.PostContractSchemaAvailable = postContractList.SchemaAvailable;
        scorecard.PostContractReviews = postContractList.Items;

        // Isolate unverified legacy reviews from risk calibration & verified KPI averages
        var verifiedReviews = postContractList.Items
            .Where(r => r.IsVerified && r.DeliveryId.HasValue)
            .ToList();
        scorecard.PostContractReviewCount = verifiedReviews.Count;
        scorecard.UnverifiedPostContractReviewCount = postContractList.Items.Count - verifiedReviews.Count;
        if (verifiedReviews.Count > 0)
        {
            scorecard.AveragePostContractKpi = Math.Round(verifiedReviews.Average(r => r.OverallKpiScore), 2);
            scorecard.AverageOnTimeDeliveryRate = Math.Round(verifiedReviews.Average(r => r.OnTimeDeliveryRate), 1);
            scorecard.AverageQualityAcceptanceRate = Math.Round(verifiedReviews.Average(r => r.QualityAcceptanceRate), 1);
            scorecard.AveragePriceComplianceRate = Math.Round(verifiedReviews.Average(r => r.PriceComplianceRate), 1);
        }

        _riskScoringService.EvaluateRisk(scorecard);
        return scorecard;
    }
}
