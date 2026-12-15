using System.Text.Json;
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
    private static readonly SemaphoreSlim InMemoryWriteLock = new(1, 1);

    private readonly ApplicationDbContext _context;
    private readonly IWebhookDispatcher? _webhookDispatcher;
    private readonly IWebhookOutboxService? _webhookOutbox;
    private readonly ILogger<PostContractReviewService> _logger;

    public PostContractReviewService(
        ApplicationDbContext context,
        IWebhookDispatcher? webhookDispatcher = null,
        ILogger<PostContractReviewService>? logger = null,
        IWebhookOutboxService? webhookOutbox = null)
    {
        _context = context;
        _webhookDispatcher = webhookDispatcher;
        _logger = logger ?? NullLogger<PostContractReviewService>.Instance;
        _webhookOutbox = webhookOutbox;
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

    public async Task<List<ContractAwardDeliveryItemViewModel>> GetConfirmedDeliveriesForBatchAsync(int batchId)
    {
        try
        {
            return await _context.ContractAwardDeliveries
                .AsNoTracking()
                .Include(d => d.Supplier)
                .Include(d => d.ConfirmedByNavigation)
                .Where(d => d.BatchId == batchId && d.Status == "Confirmed")
                .OrderByDescending(d => d.ConfirmedAt)
                .ThenByDescending(d => d.DeliveryId)
                .Select(d => new ContractAwardDeliveryItemViewModel
                {
                    DeliveryId = d.DeliveryId,
                    BatchId = d.BatchId,
                    ApprovalId = d.ApprovalId,
                    SupplierId = d.SupplierId,
                    SupplierCode = d.Supplier != null ? d.Supplier.SupplierCode : string.Empty,
                    SupplierName = d.Supplier != null ? d.Supplier.SupplierName : string.Empty,
                    ContractReference = d.ContractReference,
                    DeliveryPeriod = d.DeliveryPeriod,
                    AwardedQuantity = d.AwardedQuantity,
                    EvidenceSource = d.EvidenceSource,
                    IsAuthorizedSplitAward = !string.IsNullOrWhiteSpace(d.SplitAwardJustification),
                    SplitAwardJustification = d.SplitAwardJustification,
                    ConfirmedByName = d.ConfirmedByNavigation != null ? d.ConfirmedByNavigation.FullName : "System",
                    ConfirmedAt = d.ConfirmedAt,
                    Status = d.Status
                })
                .ToListAsync();
        }
        catch (Exception ex) when (IsSchemaMissingException(ex))
        {
            _logger.LogWarning(ex, "ContractAwardDeliveries schema table is not yet provisioned on the connected database.");
            return new List<ContractAwardDeliveryItemViewModel>();
        }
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
                .Include(r => r.Delivery)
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
                    DeliveryId = r.DeliveryId,
                    ContractReference = r.Delivery != null ? r.Delivery.ContractReference : null,
                    ReviewPeriod = r.ReviewPeriod,
                    EvidenceReference = r.EvidenceReference,
                    IsVerified = r.IsVerified,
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
                .Include(r => r.Delivery)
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
                    DeliveryId = r.DeliveryId,
                    ContractReference = r.Delivery != null ? r.Delivery.ContractReference : null,
                    ReviewPeriod = r.ReviewPeriod,
                    EvidenceReference = r.EvidenceReference,
                    IsVerified = r.IsVerified,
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

    public async Task<ContractAwardDeliveryItemViewModel> ConfirmContractDeliveryAsync(
        int batchId,
        ContractAwardDeliveryInputModel input,
        int confirmedByUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var batch = await _context.EvaluationBatches
            .AsSplitQuery()
            .Include(b => b.Suppliers)
            .FirstOrDefaultAsync(b => b.BatchId == batchId, cancellationToken)
            ?? throw new BusinessRuleException($"Evaluation batch #{batchId} not found.");

        if (!string.Equals(batch.Status, BatchStatus.Completed, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("Contract delivery confirmation is only allowed after the evaluation batch is Completed.");
        }

        var finalApproval = await _context.Approvals
            .AsNoTracking()
            .Where(a => a.BatchId == batchId && a.IsFinal && a.Status == ApprovalStatus.Approved)
            .OrderByDescending(a => a.ApprovalDate)
            .ThenByDescending(a => a.ApprovalId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessRuleException("Cannot confirm contract delivery because this Completed batch lacks a final Approved decision.");

        var actor = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserId == confirmedByUserId, cancellationToken);

        if (actor == null || !string.Equals(actor.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("Confirming user does not exist or is inactive.");
        }

        if (!string.Equals(actor.Role, UserRole.Administrator, StringComparison.Ordinal) &&
            !string.Equals(actor.Role, UserRole.Manager, StringComparison.Ordinal) &&
            !string.Equals(actor.Role, UserRole.PurchasingStaff, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("You do not have permission to confirm contract deliveries.");
        }

        var supplier = batch.Suppliers.FirstOrDefault(s => s.SupplierId == input.SupplierId)
            ?? throw new BusinessRuleException("Selected supplier does not belong to this evaluation batch.");

        var isPrimaryWinner = finalApproval.SelectedSupplierId.HasValue &&
                              finalApproval.SelectedSupplierId.Value == input.SupplierId;

        string? splitJustification = string.IsNullOrWhiteSpace(input.SplitAwardJustification)
            ? null
            : input.SplitAwardJustification.Trim();

        if (!isPrimaryWinner)
        {
            if (!input.IsAuthorizedSplitAward)
            {
                throw new BusinessRuleException(
                    $"Supplier '{supplier.SupplierCode}' is not the approved final awardee for batch #{batch.BatchCode}. Participation or simulation results do not confer delivery authority unless an Authorized Split Award is approved by a Manager or Administrator.");
            }

            if (!string.Equals(actor.Role, UserRole.Administrator, StringComparison.Ordinal) &&
                !string.Equals(actor.Role, UserRole.Manager, StringComparison.Ordinal))
            {
                throw new BusinessRuleException("Only a Manager or Administrator can confirm an authorized split-award delivery for a non-primary supplier.");
            }

            if (!input.AwardedQuantity.HasValue || input.AwardedQuantity.Value <= 0m)
            {
                throw new BusinessRuleException("Authorized split-award deliveries must specify a positive Awarded Quantity.");
            }

            if (string.IsNullOrWhiteSpace(splitJustification) || splitJustification.Length < 10)
            {
                throw new BusinessRuleException("Authorized split-award deliveries require a documented justification (minimum 10 characters).");
            }
        }
        else if (input.AwardedQuantity.HasValue && input.AwardedQuantity.Value <= 0m)
        {
            throw new BusinessRuleException("Awarded quantity must be greater than zero when provided.");
        }

        if (splitJustification != null && splitJustification.Length > 500)
        {
            throw new BusinessRuleException("Split-award justification cannot exceed 500 characters.");
        }

        var contractRef = (input.ContractReference ?? string.Empty).Trim();
        var deliveryPeriod = (input.DeliveryPeriod ?? string.Empty).Trim();
        var evidenceSource = (input.EvidenceSource ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(contractRef) || contractRef.Length > 100)
        {
            throw new BusinessRuleException("Contract Reference is required (1–100 characters).");
        }

        if (string.IsNullOrWhiteSpace(deliveryPeriod) || deliveryPeriod.Length > 30)
        {
            throw new BusinessRuleException("Delivery Period is required (1–30 characters).");
        }

        if (string.IsNullOrWhiteSpace(evidenceSource) || evidenceSource.Length > 255)
        {
            throw new BusinessRuleException("Evidence Source (e.g., PO/GRN/POD reference) is required (1–255 characters).");
        }

        var nowUtc = DateTime.UtcNow;
        var entity = new ContractAwardDelivery
        {
            BatchId = batchId,
            ApprovalId = finalApproval.ApprovalId,
            SupplierId = input.SupplierId,
            ContractReference = contractRef,
            DeliveryPeriod = deliveryPeriod,
            AwardedQuantity = input.AwardedQuantity.HasValue ? Math.Round(input.AwardedQuantity.Value, 4) : null,
            EvidenceSource = evidenceSource,
            SplitAwardJustification = splitJustification,
            ConfirmedBy = confirmedByUserId,
            ConfirmedAt = nowUtc,
            Status = "Confirmed"
        };

        var isRelational = _context.Database.IsRelational();
        if (!isRelational)
        {
            await InMemoryWriteLock.WaitAsync(cancellationToken);
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = isRelational
                    ? await _context.Database.BeginTransactionAsync(cancellationToken)
                    : null;
                try
                {
                    var duplicateExists = await _context.ContractAwardDeliveries
                        .AsNoTracking()
                        .AnyAsync(
                            d => d.BatchId == batchId &&
                                 d.SupplierId == input.SupplierId &&
                                 d.ContractReference == contractRef,
                            cancellationToken);

                    if (duplicateExists)
                    {
                        throw new BusinessRuleException(
                            $"Contract reference '{contractRef}' has already been confirmed for supplier '{supplier.SupplierCode}' in batch {batch.BatchCode}.");
                    }

                    _context.ContractAwardDeliveries.Add(entity);
                    await _context.SaveChangesAsync(cancellationToken);

                    _context.AuditLogs.Add(new AuditLog
                    {
                        UserId = confirmedByUserId,
                        ActionType = AuditActions.ConfirmContractDelivery,
                        TargetTable = "ContractAwardDeliveries",
                        TargetId = entity.DeliveryId,
                        NewValue = JsonSerializer.Serialize(new
                        {
                            entity.DeliveryId,
                            entity.BatchId,
                            entity.ApprovalId,
                            entity.SupplierId,
                            supplier.SupplierCode,
                            entity.ContractReference,
                            entity.DeliveryPeriod,
                            entity.AwardedQuantity,
                            entity.EvidenceSource,
                            IsSplitAward = !isPrimaryWinner
                        }),
                        ActionTime = nowUtc,
                        Description = $"Confirmed contract delivery '{contractRef}' ({deliveryPeriod}) for {supplier.SupplierCode} on Batch #{batchId}."
                    });

                    await _context.SaveChangesAsync(cancellationToken);
                    if (transaction != null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }
                }
                catch
                {
                    if (transaction != null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }
                    throw;
                }
            });
        }
        catch (Exception ex) when (IsSchemaMissingException(ex))
        {
            throw new BusinessRuleException("ContractAwardDeliveries database schema is not provisioned yet. Apply database/patches/20261216_phase5_integrity_and_enterprise_readiness.sql.");
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            throw new BusinessRuleException($"Contract reference '{contractRef}' is already confirmed for this supplier and batch.");
        }
        finally
        {
            if (!isRelational)
            {
                InMemoryWriteLock.Release();
            }
        }

        return new ContractAwardDeliveryItemViewModel
        {
            DeliveryId = entity.DeliveryId,
            BatchId = batchId,
            ApprovalId = finalApproval.ApprovalId,
            SupplierId = supplier.SupplierId,
            SupplierCode = supplier.SupplierCode,
            SupplierName = supplier.SupplierName,
            ContractReference = entity.ContractReference,
            DeliveryPeriod = entity.DeliveryPeriod,
            AwardedQuantity = entity.AwardedQuantity,
            EvidenceSource = entity.EvidenceSource,
            IsAuthorizedSplitAward = !isPrimaryWinner,
            SplitAwardJustification = entity.SplitAwardJustification,
            ConfirmedByName = actor.FullName,
            ConfirmedAt = entity.ConfirmedAt,
            Status = entity.Status
        };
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

        var finalApproval = await _context.Approvals
            .AsNoTracking()
            .Where(a => a.BatchId == batchId && a.IsFinal && a.Status == ApprovalStatus.Approved)
            .OrderByDescending(a => a.ApprovalDate)
            .ThenByDescending(a => a.ApprovalId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessRuleException("Post-contract performance reviews require a valid final Approved decision record.");

        if (!userId.HasValue || userId.Value <= 0)
        {
            throw new BusinessRuleException("Reviewer user identity is required.");
        }

        var reviewer = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserId == userId.Value, cancellationToken);

        if (reviewer == null || !string.Equals(reviewer.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("Reviewer user does not exist or is inactive.");
        }

        if (!string.Equals(reviewer.Role, UserRole.Administrator, StringComparison.Ordinal) &&
            !string.Equals(reviewer.Role, UserRole.Manager, StringComparison.Ordinal) &&
            !string.Equals(reviewer.Role, UserRole.PurchasingStaff, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("You do not have permission to record post-contract KPI reviews.");
        }

        if (!input.DeliveryId.HasValue || input.DeliveryId.Value <= 0)
        {
            throw new BusinessRuleException(
                "A confirmed Contract Award Delivery (DeliveryId) is required before recording post-contract KPI reviews. Participating bidders or LP simulations are not eligible.");
        }

        var reviewPeriod = (input.ReviewPeriod ?? string.Empty).Trim();
        var evidenceRef = (input.EvidenceReference ?? string.Empty).Trim();
        var clientRequestId = (input.ClientRequestId ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(reviewPeriod) || reviewPeriod.Length > 30)
        {
            throw new BusinessRuleException("Review Period is required (1–30 characters, e.g., 2026-Q4).");
        }

        if (string.IsNullOrWhiteSpace(evidenceRef) || evidenceRef.Length > 255)
        {
            throw new BusinessRuleException("Evidence Reference (GRN / NCR / inspection report) is required (1–255 characters).");
        }

        if (string.IsNullOrWhiteSpace(clientRequestId) || clientRequestId.Length > 64)
        {
            throw new BusinessRuleException("ClientRequestId token is required for duplicate-submission protection (1–64 characters).");
        }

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

        var isRelational = _context.Database.IsRelational();
        if (!isRelational)
        {
            await InMemoryWriteLock.WaitAsync(cancellationToken);
        }

        try
        {
            PostContractReview? persisted = null;
            Supplier? deliverySupplier = null;
            ContractAwardDelivery? confirmedDelivery = null;
            var createdNew = false;

            var strategy = _context.Database.CreateExecutionStrategy();
            try
            {
                await strategy.ExecuteAsync(async () =>
                {
                    await using var transaction = isRelational
                        ? await _context.Database.BeginTransactionAsync(cancellationToken)
                        : null;
                    try
                    {
                        var existingByReq = await _context.PostContractReviews
                            .AsNoTracking()
                            .Include(r => r.Supplier)
                            .Include(r => r.Delivery)
                            .FirstOrDefaultAsync(r => r.ClientRequestId == clientRequestId, cancellationToken);

                        if (existingByReq != null)
                        {
                            if (IsMatchingIdempotentReview(
                                existingByReq,
                                batchId,
                                input.DeliveryId.Value,
                                reviewPeriod,
                                clientRequestId))
                            {
                                persisted = existingByReq;
                                confirmedDelivery = existingByReq.Delivery;
                                deliverySupplier = existingByReq.Supplier;
                                if (transaction != null)
                                {
                                    await transaction.CommitAsync(cancellationToken);
                                }
                                return;
                            }

                            throw new BusinessRuleException("Duplicate ClientRequestId was already used for a different contract review.");
                        }

                        confirmedDelivery = await _context.ContractAwardDeliveries
                            .AsNoTracking()
                            .FirstOrDefaultAsync(
                                d => d.DeliveryId == input.DeliveryId.Value &&
                                     d.BatchId == batchId &&
                                     d.Status == "Confirmed",
                                cancellationToken)
                            ?? throw new BusinessRuleException("Referenced Contract Award Delivery was not found or is not confirmed for this batch.");

                        if (input.SupplierId > 0 && confirmedDelivery.SupplierId != input.SupplierId)
                        {
                            throw new BusinessRuleException(
                                "Selected supplier does not match the confirmed Contract Award Delivery line.");
                        }

                        if (confirmedDelivery.ApprovalId != finalApproval.ApprovalId)
                        {
                            throw new BusinessRuleException(
                                "Confirmed Contract Award Delivery does not link to the active final approval.");
                        }

                        var isAuthorizedDelivery =
                            (finalApproval.SelectedSupplierId.HasValue &&
                             confirmedDelivery.SupplierId == finalApproval.SelectedSupplierId.Value) ||
                            !string.IsNullOrWhiteSpace(confirmedDelivery.SplitAwardJustification);

                        if (!isAuthorizedDelivery)
                        {
                            throw new BusinessRuleException(
                                "Delivery line lacks final awardee status or authorized split-award justification.");
                        }

                        deliverySupplier = batch.Suppliers.FirstOrDefault(s => s.SupplierId == confirmedDelivery.SupplierId)
                            ?? throw new BusinessRuleException("Supplier on contract delivery does not belong to this batch.");

                        var existingByPeriod = await _context.PostContractReviews
                            .AsNoTracking()
                            .Include(r => r.Supplier)
                            .Include(r => r.Delivery)
                            .FirstOrDefaultAsync(
                                r => r.DeliveryId == confirmedDelivery.DeliveryId &&
                                     r.ReviewPeriod == reviewPeriod,
                                cancellationToken);

                        if (existingByPeriod != null)
                        {
                            if (IsMatchingIdempotentReview(
                                existingByPeriod,
                                batchId,
                                input.DeliveryId.Value,
                                reviewPeriod,
                                clientRequestId))
                            {
                                persisted = existingByPeriod;
                                confirmedDelivery = existingByPeriod.Delivery;
                                deliverySupplier = existingByPeriod.Supplier;
                                if (transaction != null)
                                {
                                    await transaction.CommitAsync(cancellationToken);
                                }
                                return;
                            }

                            throw new BusinessRuleException(
                                $"A verified post-contract KPI review has already been recorded for contract '{confirmedDelivery.ContractReference}' in period '{reviewPeriod}'.");
                        }

                        var nowUtc = DateTime.UtcNow;
                        var entity = new PostContractReview
                        {
                            BatchId = batchId,
                            SupplierId = confirmedDelivery.SupplierId,
                            DeliveryId = confirmedDelivery.DeliveryId,
                            ReviewedBy = userId.Value,
                            ReviewPeriod = reviewPeriod,
                            EvidenceReference = evidenceRef,
                            ClientRequestId = clientRequestId,
                            IsVerified = true,
                            OnTimeDeliveryRate = Math.Round(input.OnTimeDeliveryRate, 2),
                            QualityAcceptanceRate = Math.Round(input.QualityAcceptanceRate, 2),
                            PriceComplianceRate = Math.Round(input.PriceComplianceRate, 2),
                            ServiceResponsivenessScore = Math.Round(input.ServiceResponsivenessScore, 2),
                            OverallKpiScore = overall,
                            ReviewNotes = notes,
                            ReviewedAt = nowUtc
                        };

                        _context.PostContractReviews.Add(entity);
                        await _context.SaveChangesAsync(cancellationToken);

                        _context.AuditLogs.Add(new AuditLog
                        {
                            UserId = userId.Value,
                            ActionType = AuditActions.RecordPostContractReview,
                            TargetTable = "PostContractReviews",
                            TargetId = entity.ReviewId,
                            NewValue = JsonSerializer.Serialize(new
                            {
                                entity.ReviewId,
                                entity.BatchId,
                                entity.DeliveryId,
                                entity.SupplierId,
                                deliverySupplier.SupplierCode,
                                confirmedDelivery.ContractReference,
                                entity.ReviewPeriod,
                                entity.EvidenceReference,
                                entity.ClientRequestId,
                                entity.OnTimeDeliveryRate,
                                entity.QualityAcceptanceRate,
                                entity.PriceComplianceRate,
                                entity.ServiceResponsivenessScore,
                                entity.OverallKpiScore,
                                entity.IsVerified
                            }),
                            ActionTime = nowUtc,
                            Description = $"Recorded verified KPI for {deliverySupplier.SupplierCode} ({reviewPeriod}, Delivery #{confirmedDelivery.DeliveryId}) on Batch #{batchId}."
                        });

                        if (_webhookOutbox != null)
                        {
                            await _webhookOutbox.StageInCurrentTransactionAsync(
                                "post_contract.reviewed",
                                $"review:{entity.ReviewId}:req:{entity.ClientRequestId}",
                                new
                                {
                                    batchId,
                                    deliveryId = entity.DeliveryId,
                                    supplierId = entity.SupplierId,
                                    supplierCode = deliverySupplier.SupplierCode,
                                    reviewId = entity.ReviewId,
                                    reviewPeriod = entity.ReviewPeriod,
                                    overallKpiScore = entity.OverallKpiScore,
                                    reviewedAtUtc = nowUtc
                                },
                                nowUtc,
                                cancellationToken);
                        }

                        await _context.SaveChangesAsync(cancellationToken);
                        if (transaction != null)
                        {
                            await transaction.CommitAsync(cancellationToken);
                        }

                        persisted = entity;
                        createdNew = true;
                    }
                    catch
                    {
                        if (transaction != null)
                        {
                            await transaction.RollbackAsync(cancellationToken);
                        }
                        throw;
                    }
                });
            }
            catch (Exception ex) when (IsSchemaMissingException(ex))
            {
                throw new BusinessRuleException("Post-contract reviews database schema is not provisioned yet. Apply database/patches/20261216_phase5_integrity_and_enterprise_readiness.sql.");
            }
            catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
            {
                _context.ChangeTracker.Clear();
                var concurrentByReq = await _context.PostContractReviews
                    .AsNoTracking()
                    .Include(r => r.Supplier)
                    .Include(r => r.Delivery)
                    .FirstOrDefaultAsync(r => r.ClientRequestId == clientRequestId, cancellationToken);

                if (concurrentByReq != null &&
                    IsMatchingIdempotentReview(
                        concurrentByReq,
                        batchId,
                        input.DeliveryId.Value,
                        reviewPeriod,
                        clientRequestId))
                {
                    persisted = concurrentByReq;
                    confirmedDelivery = concurrentByReq.Delivery;
                    deliverySupplier = concurrentByReq.Supplier;
                    createdNew = false;
                }
                else if (concurrentByReq != null)
                {
                    throw new BusinessRuleException(
                        "Duplicate ClientRequestId was already used for a different contract review.");
                }
                else
                {
                    throw new BusinessRuleException(
                        $"A verified post-contract KPI review has already been recorded for this delivery in period '{reviewPeriod}'.");
                }
            }

            if (createdNew && _webhookOutbox == null && _webhookDispatcher != null && persisted != null && deliverySupplier != null)
            {
                await _webhookDispatcher.DispatchAsync(
                    "post_contract.reviewed",
                    new
                    {
                        batchId,
                        batch.BatchCode,
                        deliveryId = persisted.DeliveryId,
                        contractReference = confirmedDelivery?.ContractReference,
                        reviewPeriod = persisted.ReviewPeriod,
                        supplierId = deliverySupplier.SupplierId,
                        deliverySupplier.SupplierCode,
                        overallKpiScore = persisted.OverallKpiScore,
                        persisted.ReviewedAt
                    },
                    cancellationToken);
            }

            return new PostContractReviewItemViewModel
            {
                ReviewId = persisted!.ReviewId,
                BatchId = batchId,
                BatchCode = batch.BatchCode,
                BatchName = batch.BatchName,
                SupplierId = persisted.SupplierId,
                SupplierCode = deliverySupplier?.SupplierCode ?? string.Empty,
                SupplierName = deliverySupplier?.SupplierName ?? string.Empty,
                DeliveryId = persisted.DeliveryId,
                ContractReference = confirmedDelivery?.ContractReference,
                ReviewPeriod = persisted.ReviewPeriod,
                EvidenceReference = persisted.EvidenceReference,
                IsVerified = persisted.IsVerified,
                ReviewerName = reviewer.FullName,
                OnTimeDeliveryRate = persisted.OnTimeDeliveryRate,
                QualityAcceptanceRate = persisted.QualityAcceptanceRate,
                PriceComplianceRate = persisted.PriceComplianceRate,
                ServiceResponsivenessScore = persisted.ServiceResponsivenessScore,
                OverallKpiScore = persisted.OverallKpiScore,
                ReviewNotes = persisted.ReviewNotes,
                ReviewedAt = persisted.ReviewedAt
            };
        }
        finally
        {
            if (!isRelational)
            {
                InMemoryWriteLock.Release();
            }
        }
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

    private static bool IsMatchingIdempotentReview(
        PostContractReview existing,
        int batchId,
        int deliveryId,
        string reviewPeriod,
        string clientRequestId)
    {
        return string.Equals(existing.ClientRequestId, clientRequestId, StringComparison.Ordinal) &&
               existing.BatchId == batchId &&
               existing.DeliveryId == deliveryId &&
               string.Equals(existing.ReviewPeriod, reviewPeriod, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627))
            {
                return true;
            }
        }
        return false;
    }
}
