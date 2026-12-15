namespace SupplierSelectionDSS.Infrastructure.Webhooks;

public interface IWebhookDispatcher
{
    Task DispatchAsync(
        string eventType,
        object payload,
        CancellationToken cancellationToken = default);
}
