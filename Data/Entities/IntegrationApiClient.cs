using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SupplierSelectionDSS.Data.Entities;

[Table("IntegrationApiClients")]
[Index("ClientCode", Name = "UQ_IntegrationApiClients_Code", IsUnique = true)]
public partial class IntegrationApiClient
{
    [Key]
    [Column("ClientID")]
    public int ClientId { get; set; }

    [StringLength(50)]
    public string ClientCode { get; set; } = null!;

    [StringLength(150)]
    public string ClientName { get; set; } = null!;

    [StringLength(128)]
    public string ApiKeyHash { get; set; } = null!;

    [StringLength(255)]
    public string AllowedScopes { get; set; } = null!;

    [StringLength(20)]
    public string Status { get; set; } = "Active";

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? RevokedAtUtc { get; set; }

    public DateTime? LastUsedAtUtc { get; set; }
}
