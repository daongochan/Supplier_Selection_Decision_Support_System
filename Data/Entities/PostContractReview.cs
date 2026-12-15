using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SupplierSelectionDSS.Data.Entities;

[Table("PostContractReviews")]
[Index("SupplierId", "ReviewedAt", IsDescending = new[] { false, true }, Name = "IX_PostContractReviews_Supplier_Date")]
public partial class PostContractReview
{
    [Key]
    [Column("ReviewID")]
    public int ReviewId { get; set; }

    [Column("BatchID")]
    public int BatchId { get; set; }

    [Column("SupplierID")]
    public int SupplierId { get; set; }

    [Column("DeliveryID")]
    public int? DeliveryId { get; set; }

    public int? ReviewedBy { get; set; }

    [StringLength(30)]
    public string ReviewPeriod { get; set; } = string.Empty;

    [StringLength(255)]
    public string? EvidenceReference { get; set; }

    [StringLength(64)]
    public string ClientRequestId { get; set; } = string.Empty;

    public bool IsVerified { get; set; }

    [Column(TypeName = "decimal(5, 2)")]
    public decimal OnTimeDeliveryRate { get; set; }

    [Column(TypeName = "decimal(5, 2)")]
    public decimal QualityAcceptanceRate { get; set; }

    [Column(TypeName = "decimal(5, 2)")]
    public decimal PriceComplianceRate { get; set; }

    [Column(TypeName = "decimal(4, 2)")]
    public decimal ServiceResponsivenessScore { get; set; }

    [Column(TypeName = "decimal(5, 2)")]
    public decimal OverallKpiScore { get; set; }

    [StringLength(500)]
    public string? ReviewNotes { get; set; }

    public DateTime ReviewedAt { get; set; }

    [ForeignKey("BatchId")]
    [InverseProperty("PostContractReviews")]
    public virtual EvaluationBatch Batch { get; set; } = null!;

    [ForeignKey("DeliveryId")]
    [InverseProperty("PostContractReviews")]
    public virtual ContractAwardDelivery? Delivery { get; set; }

    [ForeignKey("SupplierId")]
    [InverseProperty("PostContractReviews")]
    public virtual Supplier Supplier { get; set; } = null!;

    [ForeignKey("ReviewedBy")]
    [InverseProperty("PostContractReviews")]
    public virtual User? ReviewedByNavigation { get; set; }
}
