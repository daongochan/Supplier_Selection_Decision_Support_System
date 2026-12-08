using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SupplierSelectionDSS.Data.Entities;

[Table("AHPEvaluatorAssignments")]
[Index("BatchId", "Status", Name = "IX_AHPEvaluator_Batch")]
[Index("BatchId", "UserId", Name = "UQ_AHPEvaluator", IsUnique = true)]
public partial class AhpevaluatorAssignment
{
    [Key]
    [Column("AssignmentID")]
    public int AssignmentId { get; set; }

    [Column("BatchID")]
    public int BatchId { get; set; }

    [Column("UserID")]
    public int UserId { get; set; }

    [Column(TypeName = "decimal(5, 4)")]
    public decimal ExpertWeight { get; set; }

    [StringLength(20)]
    public string Status { get; set; } = null!;

    public DateTime AssignedAt { get; set; }

    public DateTime? SubmittedAt { get; set; }

    [Column("IndividualCR", TypeName = "decimal(10, 6)")]
    public decimal? IndividualCr { get; set; }

    public bool? IsConsistent { get; set; }

    [ForeignKey("BatchId")]
    [InverseProperty("AhpevaluatorAssignments")]
    public virtual EvaluationBatch Batch { get; set; } = null!;

    [ForeignKey("UserId")]
    [InverseProperty("AhpevaluatorAssignments")]
    public virtual User User { get; set; } = null!;
}
