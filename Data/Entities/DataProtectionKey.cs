using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SupplierSelectionDSS.Data.Entities;

[Table("DataProtectionKeys")]
public partial class DataProtectionKey
{
    [Key]
    [Column("KeyID")]
    public int KeyId { get; set; }

    [StringLength(255)]
    public string? FriendlyName { get; set; }

    public string XmlData { get; set; } = null!;

    public DateTime CreatedAtUtc { get; set; }
}
