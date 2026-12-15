using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SupplierSelectionDSS.Data.Entities;

[Table("WebhookOutboxMessages")]
[Index("Status", "NextAttemptAtUtc", Name = "IX_WebhookOutbox_Status_NextAttempt")]
[Index("EventId", "TargetUrl", Name = "UQ_WebhookOutbox_Event_Target", IsUnique = true)]
public partial class WebhookOutboxMessage
{
    [Key]
    [Column("OutboxID")]
    public int OutboxId { get; set; }

    [StringLength(64)]
    public string EventId { get; set; } = null!;

    [StringLength(80)]
    public string EventType { get; set; } = null!;

    [StringLength(500)]
    public string TargetUrl { get; set; } = null!;

    public string PayloadJson { get; set; } = null!;

    [StringLength(25)]
    public string Status { get; set; } = "Pending";

    public int AttemptCount { get; set; }

    public int MaxAttempts { get; set; } = 5;

    public DateTime NextAttemptAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? DeliveredAtUtc { get; set; }

    public int? LastHttpStatus { get; set; }

    [StringLength(500)]
    public string? LastError { get; set; }
}
