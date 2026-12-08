using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SupplierSelectionDSS.Data.Entities;

[Table("AHPEvaluatorComparisons")]
[Index("BatchId", "UserId", Name = "IX_AHPEvalComp_Batch_User")]
[Index("BatchId", "UserId", "CriteriaRowId", "CriteriaColId", Name = "UQ_AHPEvalComp", IsUnique = true)]
public partial class AhpevaluatorComparison
{
    [Key]
    [Column("EvaluatorComparisonID")]
    public int EvaluatorComparisonId { get; set; }

    [Column("BatchID")]
    public int BatchId { get; set; }

    [Column("UserID")]
    public int UserId { get; set; }

    [Column("CriteriaRowID")]
    public int CriteriaRowId { get; set; }

    [Column("CriteriaColID")]
    public int CriteriaColId { get; set; }

    [Column(TypeName = "decimal(10, 4)")]
    public decimal ComparisonValue { get; set; }

    public DateTime EvaluatedAt { get; set; }

    [ForeignKey("BatchId")]
    [InverseProperty("AhpevaluatorComparisons")]
    public virtual EvaluationBatch Batch { get; set; } = null!;

    [ForeignKey("UserId")]
    [InverseProperty("AhpevaluatorComparisons")]
    public virtual User User { get; set; } = null!;

    [ForeignKey("CriteriaColId")]
    [InverseProperty("AhpevaluatorComparisonCriteriaCols")]
    public virtual Criterion CriteriaCol { get; set; } = null!;

    [ForeignKey("CriteriaRowId")]
    [InverseProperty("AhpevaluatorComparisonCriteriaRows")]
    public virtual Criterion CriteriaRow { get; set; } = null!;
}
