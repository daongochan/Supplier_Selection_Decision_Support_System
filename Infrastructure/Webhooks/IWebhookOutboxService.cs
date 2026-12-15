using SupplierSelectionDSS.Data.Entities;

namespace SupplierSelectionDSS.Infrastructure.Webhooks;

public interface IWebhookOutboxService
{
    Task<IReadOnlyList<WebhookOutboxMessage>> StageInCurrentTransactionAsync(
        string eventType,
        string deterministicEventKey,
        object payload,
        DateTime? occurredAtUtc = null,
        CancellationToken cancellationToken = default);
}
