using System.ComponentModel.DataAnnotations;

namespace SupplierSelectionDSS.Models;

public class ContractAwardDeliveryInputModel
{
    [Required]
    [Range(1, int.MaxValue)]
    public int SupplierId { get; set; }

    [Required(ErrorMessage = "Contract reference / PO number is required.")]
    [StringLength(100, MinimumLength = 2)]
    public string ContractReference { get; set; } = string.Empty;

    [Required(ErrorMessage = "Delivery period is required.")]
    [StringLength(30, MinimumLength = 2)]
    public string DeliveryPeriod { get; set; } = string.Empty;

    [Required(ErrorMessage = "Delivery evidence source (GRN / signed POD / ERP receipt) is required.")]
    [StringLength(255, MinimumLength = 2)]
    public string EvidenceSource { get; set; } = string.Empty;

    [Range(0.0001, 1_000_000_000)]
    public decimal? AwardedQuantity { get; set; }

    public bool IsAuthorizedSplitAward { get; set; }

    [StringLength(500)]
    public string? SplitAwardJustification { get; set; }
}

public class ContractAwardDeliveryItemViewModel
{
    public int DeliveryId { get; set; }

    public int BatchId { get; set; }

    public int ApprovalId { get; set; }

    public int SupplierId { get; set; }

    public string SupplierCode { get; set; } = string.Empty;

    public string SupplierName { get; set; } = string.Empty;

    public string ContractReference { get; set; } = string.Empty;

    public string DeliveryPeriod { get; set; } = string.Empty;

    public decimal? AwardedQuantity { get; set; }

    public string EvidenceSource { get; set; } = string.Empty;

    public bool IsAuthorizedSplitAward { get; set; }

    public string? SplitAwardJustification { get; set; }

    public string ConfirmedByName { get; set; } = "System";

    public DateTime ConfirmedAt { get; set; }

    public string Status { get; set; } = "Confirmed";
}

public class PostContractReviewInputModel
{
    [Required(ErrorMessage = "A confirmed Contract Award Delivery line must be selected.")]
    [Range(1, int.MaxValue, ErrorMessage = "A confirmed Contract Award Delivery line must be selected.")]
    public int? DeliveryId { get; set; }

    public int SupplierId { get; set; }

    [Required(ErrorMessage = "Review period is required.")]
    [StringLength(30, MinimumLength = 2)]
    public string ReviewPeriod { get; set; } = string.Empty;

    [Required(ErrorMessage = "Evidence reference (GRN / NCR / invoice audit ref) is required.")]
    [StringLength(255, MinimumLength = 2)]
    public string EvidenceReference { get; set; } = string.Empty;

    [Required(ErrorMessage = "Client request correlation token is required.")]
    [StringLength(64, MinimumLength = 4)]
    public string ClientRequestId { get; set; } = string.Empty;

    [Range(0, 100)]
    public decimal OnTimeDeliveryRate { get; set; } = 95m;

    [Range(0, 100)]
    public decimal QualityAcceptanceRate { get; set; } = 98m;

    [Range(0, 100)]
    public decimal PriceComplianceRate { get; set; } = 100m;

    [Range(0, 10)]
    public decimal ServiceResponsivenessScore { get; set; } = 8.5m;

    [StringLength(500)]
    public string? ReviewNotes { get; set; }
}

public class PostContractReviewItemViewModel
{
    public int ReviewId { get; set; }

    public int BatchId { get; set; }

    public string BatchCode { get; set; } = string.Empty;

    public string BatchName { get; set; } = string.Empty;

    public int SupplierId { get; set; }

    public string SupplierCode { get; set; } = string.Empty;

    public string SupplierName { get; set; } = string.Empty;

    public int? DeliveryId { get; set; }

    public string? ContractReference { get; set; }

    public string ReviewPeriod { get; set; } = string.Empty;

    public string? EvidenceReference { get; set; }

    public bool IsVerified { get; set; }

    public string VerificationBadge => IsVerified && DeliveryId.HasValue
        ? "Verified Contract Delivery"
        : "Unverified — Pending Reconciliation (Excluded from Risk)";

    public string ReviewerName { get; set; } = "System";

    public decimal OnTimeDeliveryRate { get; set; }

    public decimal QualityAcceptanceRate { get; set; }

    public decimal PriceComplianceRate { get; set; }

    public decimal ServiceResponsivenessScore { get; set; }

    public decimal OverallKpiScore { get; set; }

    public string? ReviewNotes { get; set; }

    public DateTime ReviewedAt { get; set; }
}

public class PostContractReviewListResult
{
    public bool SchemaAvailable { get; set; } = true;

    public List<PostContractReviewItemViewModel> Items { get; set; } = new();
}
