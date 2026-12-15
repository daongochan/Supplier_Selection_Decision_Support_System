using System.ComponentModel.DataAnnotations;

namespace SupplierSelectionDSS.Models;

public class PostContractReviewInputModel
{
    public int SupplierId { get; set; }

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
