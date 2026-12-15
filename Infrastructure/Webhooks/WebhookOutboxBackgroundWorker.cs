using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Infrastructure.Webhooks;

public class WebhookOutboxBackgroundWorker : BackgroundService
{
    private readonly WebhookOutboxDeliveryService _deliveryService;
    private readonly IOptionsMonitor<WebhookOptions> _optionsMonitor;
    private readonly ILogger<WebhookOutboxBackgroundWorker> _logger;

    public WebhookOutboxBackgroundWorker(
        WebhookOutboxDeliveryService deliveryService,
        IOptionsMonitor<WebhookOptions> optionsMonitor,
        ILogger<WebhookOutboxBackgroundWorker> logger)
    {
        _deliveryService = deliveryService;
        _optionsMonitor = optionsMonitor;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = _optionsMonitor.CurrentValue ?? new WebhookOptions();
            var pollSeconds = Math.Clamp(options.PollIntervalSeconds, 1, 60);

            if (options.Enabled)
            {
                try
                {
                    await _deliveryService.ProcessPendingBatchAsync(cancellationToken: stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unhandled exception while polling transactional webhook outbox.");
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(pollSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
