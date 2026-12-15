using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Infrastructure.Webhooks;

public class WebhookOutboxDeliveryService
{
    public const int BatchSize = 25;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<WebhookOptions> _optionsMonitor;
    private readonly ILogger<WebhookOutboxDeliveryService> _logger;

    public WebhookOutboxDeliveryService(
        IServiceScopeFactory scopeFactory,
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<WebhookOptions> optionsMonitor,
        ILogger<WebhookOutboxDeliveryService>? logger = null)
    {
        _scopeFactory = scopeFactory;
        _httpClientFactory = httpClientFactory;
        _optionsMonitor = optionsMonitor;
        _logger = logger ?? NullLogger<WebhookOutboxDeliveryService>.Instance;
    }

    public async Task<int> ProcessPendingBatchAsync(
        DateTime? utcNowOverride = null,
        CancellationToken cancellationToken = default)
    {
        var options = _optionsMonitor.CurrentValue ?? new WebhookOptions();
        if (!options.Enabled)
        {
            return 0;
        }

        var nowUtc = utcNowOverride ?? DateTime.UtcNow;

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var dueMessages = await db.WebhookOutboxMessages
            .Where(m => (m.Status == "Pending" || m.Status == "Processing") && m.NextAttemptAtUtc <= nowUtc)
            .OrderBy(m => m.NextAttemptAtUtc)
            .ThenBy(m => m.OutboxId)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        if (dueMessages.Count == 0)
        {
            return 0;
        }

        // Claim lease to avoid duplicate concurrent delivery if another worker runs
        foreach (var msg in dueMessages)
        {
            msg.Status = "Processing";
            msg.NextAttemptAtUtc = nowUtc.AddMinutes(2);
        }

        await db.SaveChangesAsync(cancellationToken);

        var secret = options.SigningSecret?.Trim();
        var hasValidSecret = !string.IsNullOrEmpty(secret) && secret.Length >= OutboundWebhookDispatcher.MinimumSecretLength;
        var baseDelaySeconds = Math.Clamp(options.BaseRetryDelaySeconds, 1, 60);
        var client = _httpClientFactory.CreateClient(OutboundWebhookDispatcher.ClientName);
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 2, 30));

        var processedCount = 0;

        foreach (var msg in dueMessages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processedCount++;

            if (!OutboundWebhookDispatcher.TryParseHttpsEndpoint(msg.TargetUrl, out var endpointUri))
            {
                msg.AttemptCount++;
                msg.Status = "DeadLetter";
                msg.LastHttpStatus = null;
                msg.LastError = "Rejected webhook target URL: HTTPS is strictly required.";
                await db.SaveChangesAsync(cancellationToken);
                _logger.LogWarning(
                    "Moved outbox message {OutboxId} ({EventId}) to DeadLetter due to non-HTTPS target URL.",
                    msg.OutboxId,
                    msg.EventId);
                continue;
            }

            if (!hasValidSecret || secret == null)
            {
                msg.AttemptCount++;
                msg.LastHttpStatus = null;
                msg.LastError = $"Webhook SigningSecret missing or shorter than {OutboundWebhookDispatcher.MinimumSecretLength} characters.";
                if (msg.AttemptCount >= msg.MaxAttempts)
                {
                    msg.Status = "DeadLetter";
                }
                else
                {
                    msg.Status = "Pending";
                    msg.NextAttemptAtUtc = ComputeNextRetryUtc(nowUtc, baseDelaySeconds, msg.AttemptCount);
                }

                await db.SaveChangesAsync(cancellationToken);
                continue;
            }

            var attemptNumber = msg.AttemptCount + 1;
            var timestampUnix = new DateTimeOffset(nowUtc, TimeSpan.Zero).ToUnixTimeSeconds().ToString();
            var signature = OutboundWebhookDispatcher.ComputeHmacSha256Signature(secret, timestampUnix, msg.PayloadJson);

            int? httpStatusCode = null;
            string? failureReason = null;
            var delivered = false;

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpointUri);
                req.Headers.Add("X-DSS-Event", msg.EventType);
                req.Headers.Add("X-DSS-Event-Id", msg.EventId);
                req.Headers.Add("X-DSS-Timestamp", timestampUnix);
                req.Headers.Add("X-DSS-Signature-256", signature);
                req.Headers.Add("X-DSS-Delivery-Attempt", attemptNumber.ToString());
                req.Content = new StringContent(msg.PayloadJson, Encoding.UTF8, "application/json");

                using var resp = await client.SendAsync(req, cancellationToken);
                httpStatusCode = (int)resp.StatusCode;

                if (resp.IsSuccessStatusCode)
                {
                    delivered = true;
                }
                else
                {
                    failureReason = $"Endpoint returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                if (ex is HttpRequestException httpEx && httpEx.StatusCode.HasValue)
                {
                    httpStatusCode = (int)httpEx.StatusCode.Value;
                }
                else if (ex is TaskCanceledException)
                {
                    httpStatusCode = (int)HttpStatusCode.RequestTimeout;
                }

                failureReason = $"{ex.GetType().Name}: {ex.Message}";
            }

            msg.AttemptCount = attemptNumber;
            msg.LastHttpStatus = httpStatusCode;

            if (delivered)
            {
                msg.Status = "Delivered";
                msg.DeliveredAtUtc = nowUtc;
                msg.LastError = null;
            }
            else
            {
                msg.LastError = TruncateError(failureReason);
                if (msg.AttemptCount >= msg.MaxAttempts)
                {
                    msg.Status = "DeadLetter";
                    _logger.LogError(
                        "Webhook outbox message {OutboxId} ({EventType}, {EventId}) exhausted {MaxAttempts} attempts and entered DeadLetter. LastError={LastError}",
                        msg.OutboxId,
                        msg.EventType,
                        msg.EventId,
                        msg.MaxAttempts,
                        msg.LastError);
                }
                else
                {
                    msg.Status = "Pending";
                    msg.NextAttemptAtUtc = ComputeNextRetryUtc(nowUtc, baseDelaySeconds, msg.AttemptCount);
                    _logger.LogWarning(
                        "Webhook delivery attempt {Attempt}/{MaxAttempts} failed for {OutboxId} ({EventId}); next retry at {NextRetryUtc:O}.",
                        msg.AttemptCount,
                        msg.MaxAttempts,
                        msg.OutboxId,
                        msg.EventId,
                        msg.NextAttemptAtUtc);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        return processedCount;
    }

    private static DateTime ComputeNextRetryUtc(DateTime nowUtc, int baseDelaySeconds, int attemptCount)
    {
        var exponent = Math.Clamp(attemptCount - 1, 0, 6);
        var delaySeconds = Math.Min(300, baseDelaySeconds * (1 << exponent));
        return nowUtc.AddSeconds(delaySeconds);
    }

    private static string? TruncateError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        var trimmed = message.Trim();
        return trimmed.Length <= 500 ? trimmed : trimmed[..500];
    }
}
