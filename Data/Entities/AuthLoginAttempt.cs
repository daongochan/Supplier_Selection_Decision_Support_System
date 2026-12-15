using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SupplierSelectionDSS.Data.Entities;

[Table("AuthLoginAttempts")]
[Index("UpdatedAtUtc", Name = "IX_AuthLoginAttempts_UpdatedAt")]
public partial class AuthLoginAttempt
{
    [Key]
    [StringLength(200)]
    public string AttemptKey { get; set; } = null!;

    public int FailedCount { get; set; }

    public DateTime WindowStartedAtUtc { get; set; }

    public DateTime? LockoutUntilUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
