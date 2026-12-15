using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SupplierSelectionDSS.Data.Entities;

[Table("ContractAwardDeliveries")]
[Index("BatchId", "SupplierId", Name = "IX_ContractDeliveries_Batch_Supplier")]
[Index("BatchId", "SupplierId", "ContractReference", Name = "UQ_ContractDeliveries_Ref", IsUnique = true)]
public partial class ContractAwardDelivery
{
    [Key]
    [Column("DeliveryID")]
    public int DeliveryId { get; set; }

    [Column("BatchID")]
    public int BatchId { get; set; }

    [Column("ApprovalID")]
    public int ApprovalId { get; set; }

    [Column("SupplierID")]
    public int SupplierId { get; set; }

    [StringLength(100)]
    public string ContractReference { get; set; } = null!;

    [StringLength(30)]
    public string DeliveryPeriod { get; set; } = null!;

    [Column(TypeName = "decimal(18, 4)")]
    public decimal? AwardedQuantity { get; set; }

    [StringLength(255)]
    public string EvidenceSource { get; set; } = null!;

    [StringLength(500)]
    public string? SplitAwardJustification { get; set; }

    public int ConfirmedBy { get; set; }

    public DateTime ConfirmedAt { get; set; }

    [StringLength(20)]
    public string Status { get; set; } = "Confirmed";

    [ForeignKey("ApprovalId")]
    [InverseProperty("ContractAwardDeliveries")]
    public virtual Approval Approval { get; set; } = null!;

    [ForeignKey("BatchId")]
    [InverseProperty("ContractAwardDeliveries")]
    public virtual EvaluationBatch Batch { get; set; } = null!;

    [ForeignKey("ConfirmedBy")]
    [InverseProperty("ContractAwardDeliveries")]
    public virtual User ConfirmedByNavigation { get; set; } = null!;

    [ForeignKey("SupplierId")]
    [InverseProperty("ContractAwardDeliveries")]
    public virtual Supplier Supplier { get; set; } = null!;

    [InverseProperty("Delivery")]
    public virtual ICollection<PostContractReview> PostContractReviews { get; set; } = new List<PostContractReview>();
}
