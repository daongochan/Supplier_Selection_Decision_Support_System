using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Infrastructure.Webhooks;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class PostContractReviewService
{
    private readonly ApplicationDbContext _context;
    private readonly IWebhookDispatcher? _webhookDispatcher;
    private readonly ILogger<PostContractReviewService> _logger;

    public PostContractReviewService(
        ApplicationDbContext context,
        IWebhookDispatcher? webhookDispatcher = null,
        ILogger<PostContractReviewService>? logger = null)
    {
        _context = context;
        _webhookDispatcher = webhookDispatcher;
        _logger = logger ?? NullLogger<PostContractReviewService>.Instance;
    }

    public static decimal ComputeOverallKpiScore(
        decimal onTimeDeliveryRate,
        decimal qualityAcceptanceRate,
        decimal priceComplianceRate,
        decimal serviceResponsivenessScore)
    {
        var score =
            0.35m * onTimeDeliveryRate +
            0.35m * qualityAcceptanceRate +
            0.20m * priceComplianceRate +
            0.10m * (serviceResponsivenessScore * 10.0m);

        return Math.Round(Math.Clamp(score, 0m, 100m), 2, MidpointRounding.AwayFromZero);
    }

    public async Task<PostContractReviewListResult> GetReviewsForBatchAsync(int batchId)
    {
        try
        {
            var rows = await _context.PostContractReviews
                .AsNoTracking()
                .Include(r => r.Supplier)
                .Include(r => r.ReviewedByNavigation)
                .Include(r => r.Batch)
                .Where(r => r.BatchId == batchId)
                .OrderByDescending(r => r.ReviewedAt)
                .ThenByDescending(r => r.ReviewId)
                .Select(r => new PostContractReviewItemViewModel
                {
                    ReviewId = r.ReviewId,
                    BatchId = r.BatchId,
                    BatchCode = r.Batch != null ? r.Batch.BatchCode : string.Empty,
                    BatchName = r.Batch != null ? r.Batch.BatchName : string.Empty,
                    SupplierId = r.SupplierId,
                    SupplierCode = r.Supplier != null ? r.Supplier.SupplierCode : string.Empty,
                    SupplierName = r.Supplier != null ? r.Supplier.SupplierName : string.Empty,
                    ReviewerName = r.ReviewedByNavigation != null ? r.ReviewedByNavigation.FullName : "System",
                    OnTimeDeliveryRate = r.OnTimeDeliveryRate,
                    QualityAcceptanceRate = r.QualityAcceptanceRate,
                    PriceComplianceRate = r.PriceComplianceRate,
                    ServiceResponsivenessScore = r.ServiceResponsivenessScore,
                    OverallKpiScore = r.OverallKpiScore,
                    ReviewNotes = r.ReviewNotes,
                    ReviewedAt = r.ReviewedAt
                })
                .ToListAsync();

            return new PostContractReviewListResult { SchemaAvailable = true, Items = rows };
        }
        catch (Exception ex) when (IsSchemaMissingException(ex))
        {
            _logger.LogWarning(ex, "PostContractReviews schema table is not yet provisioned on the connected database.");
            return new PostContractReviewListResult { SchemaAvailable = false };
        }
    }

    public async Task<PostContractReviewListResult> GetReviewsForSupplierAsync(int supplierId)
    {
        try
        {
            var rows = await _context.PostContractReviews
                .AsNoTracking()
                .Include(r => r.Batch)
                .Include(r => r.Supplier)
                .Include(r => r.ReviewedByNavigation)
                .Where(r => r.SupplierId == supplierId)
                .OrderByDescending(r => r.ReviewedAt)
                .ThenByDescending(r => r.ReviewId)
                .Select(r => new PostContractReviewItemViewModel
                {
                    ReviewId = r.ReviewId,
                    BatchId = r.BatchId,
                    BatchCode = r.Batch != null ? r.Batch.BatchCode : string.Empty,
                    BatchName = r.Batch != null ? r.Batch.BatchName : string.Empty,
                    SupplierId = r.SupplierId,
                    SupplierCode = r.Supplier != null ? r.Supplier.SupplierCode : string.Empty,
                    SupplierName = r.Supplier != null ? r.Supplier.SupplierName : string.Empty,
                    ReviewerName = r.ReviewedByNavigation != null ? r.ReviewedByNavigation.FullName : "System",
                    OnTimeDeliveryRate = r.OnTimeDeliveryRate,
                    QualityAcceptanceRate = r.QualityAcceptanceRate,
                    PriceComplianceRate = r.PriceComplianceRate,
                    ServiceResponsivenessScore = r.ServiceResponsivenessScore,
                    OverallKpiScore = r.OverallKpiScore,
                    ReviewNotes = r.ReviewNotes,
                    ReviewedAt = r.ReviewedAt
                })
                .ToListAsync();

            return new PostContractReviewListResult { SchemaAvailable = true, Items = rows };
        }
        catch (Exception ex) when (IsSchemaMissingException(ex))
        {
            _logger.LogWarning(ex, "PostContractReviews schema table is not yet provisioned on the connected database.");
            return new PostContractReviewListResult { SchemaAvailable = false };
        }
    }

    public async Task<PostContractReviewItemViewModel> RecordReviewAsync(
        int batchId,
        PostContractReviewInputModel input,
        int? userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var batch = await _context.EvaluationBatches
            .Include(b => b.Suppliers)
            .FirstOrDefaultAsync(b => b.BatchId == batchId, cancellationToken)
            ?? throw new BusinessRuleException($"Evaluation batch #{batchId} not found.");

        if (!string.Equals(batch.Status, BatchStatus.Completed, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("Post-contract performance reviews can only be recorded after the batch is Completed.");
        }

        var supplier = batch.Suppliers.FirstOrDefault(s => s.SupplierId == input.SupplierId)
            ?? throw new BusinessRuleException("Selected supplier does not belong to this evaluation batch.");

        if (input.OnTimeDeliveryRate < 0m || input.OnTimeDeliveryRate > 100m)
        {
            throw new BusinessRuleException("On-Time Delivery Rate must be between 0 and 100.");
        }

        if (input.QualityAcceptanceRate < 0m || input.QualityAcceptanceRate > 100m)
        {
            throw new BusinessRuleException("Quality Acceptance Rate must be between 0 and 100.");
        }

        if (input.PriceComplianceRate < 0m || input.PriceComplianceRate > 100m)
        {
            throw new BusinessRuleException("Price Compliance Rate must be between 0 and 100.");
        }

        if (input.ServiceResponsivenessScore < 0m || input.ServiceResponsivenessScore > 10m)
        {
            throw new BusinessRuleException("Service Responsiveness Score must be between 0 and 10.");
        }

        var notes = string.IsNullOrWhiteSpace(input.ReviewNotes) ? null : input.ReviewNotes.Trim();
        if (notes != null && notes.Length > 500)
        {
            throw new BusinessRuleException("Review notes cannot exceed 500 characters.");
        }

        var overall = ComputeOverallKpiScore(
            input.OnTimeDeliveryRate,
            input.QualityAcceptanceRate,
            input.PriceComplianceRate,
            input.ServiceResponsivenessScore);

        var entity = new PostContractReview
        {
            BatchId = batchId,
            SupplierId = input.SupplierId,
            ReviewedBy = userId,
            OnTimeDeliveryRate = Math.Round(input.OnTimeDeliveryRate, 2),
            QualityAcceptanceRate = Math.Round(input.QualityAcceptanceRate, 2),
            PriceComplianceRate = Math.Round(input.PriceComplianceRate, 2),
            ServiceResponsivenessScore = Math.Round(input.ServiceResponsivenessScore, 2),
            OverallKpiScore = overall,
            ReviewNotes = notes,
            ReviewedAt = DateTime.UtcNow
        };

        try
        {
            _context.PostContractReviews.Add(entity);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (IsSchemaMissingException(ex))
        {
            throw new BusinessRuleException("Post-contract reviews database schema is not provisioned yet. Apply database/patches/20261215_phase4_post_contract_reviews.sql.");
        }

        var reviewerName = "System";
        if (userId.HasValue)
        {
            reviewerName = await _context.Users
                .AsNoTracking()
                .Where(u => u.UserId == userId.Value)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync(cancellationToken) ?? "User";
        }

        if (_webhookDispatcher != null)
        {
            await _webhookDispatcher.DispatchAsync(
                "post_contract.reviewed",
                new
                {
                    batchId,
                    batch.BatchCode,
                    supplierId = supplier.SupplierId,
                    supplier.SupplierCode,
                    overallKpiScore = entity.OverallKpiScore,
                    entity.ReviewedAt
                },
                cancellationToken);
        }

        return new PostContractReviewItemViewModel
        {
            ReviewId = entity.ReviewId,
            BatchId = batchId,
            BatchCode = batch.BatchCode,
            BatchName = batch.BatchName,
            SupplierId = supplier.SupplierId,
            SupplierCode = supplier.SupplierCode,
            SupplierName = supplier.SupplierName,
            ReviewerName = reviewerName,
            OnTimeDeliveryRate = entity.OnTimeDeliveryRate,
            QualityAcceptanceRate = entity.QualityAcceptanceRate,
            PriceComplianceRate = entity.PriceComplianceRate,
            ServiceResponsivenessScore = entity.ServiceResponsivenessScore,
            OverallKpiScore = entity.OverallKpiScore,
            ReviewNotes = entity.ReviewNotes,
            ReviewedAt = entity.ReviewedAt
        };
    }

    private static bool IsSchemaMissingException(Exception ex)
    {
        for (var cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is SqlException sqlEx && (sqlEx.Number == 208 || sqlEx.Number == 207))
            {
                return true;
            }
        }
        return false;
    }
}
