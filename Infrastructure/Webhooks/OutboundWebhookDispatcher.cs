using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Infrastructure.Webhooks;

public class OutboundWebhookDispatcher : IWebhookDispatcher
{
    public const string ClientName = "DssWebhooks";
    public const int MinimumSecretLength = 16;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly WebhookOptions _options;
    private readonly ILogger<OutboundWebhookDispatcher> _logger;

    public OutboundWebhookDispatcher(
        IHttpClientFactory httpClientFactory,
        IOptions<WebhookOptions> options,
        ILogger<OutboundWebhookDispatcher>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value ?? new WebhookOptions();
        _logger = logger ?? NullLogger<OutboundWebhookDispatcher>.Instance;
    }

    public static string ComputeHmacSha256Signature(string secret, string timestampUnix, string jsonBody)
    {
        var signingKey = Encoding.UTF8.GetBytes(secret);
        var payloadBytes = Encoding.UTF8.GetBytes($"{timestampUnix}.{jsonBody}");
        var hash = HMACSHA256.HashData(signingKey, payloadBytes);
        return "sha256=" + Convert.ToHexStringLower(hash);
    }

    public static bool TryParseHttpsEndpoint(string? rawUrl, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl) ||
            !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed) ||
            parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static void ValidateEnabledConfiguration(WebhookOptions options)
    {
        if (options == null || !options.Enabled)
        {
            return;
        }

        var secret = options.SigningSecret?.Trim();
        if (string.IsNullOrEmpty(secret) || secret.Length < MinimumSecretLength)
        {
            throw new InvalidOperationException(
                $"Webhooks:SigningSecret must be configured with at least {MinimumSecretLength} characters when webhooks are enabled.");
        }

        var configuredUrls = options.EndpointUrls
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .ToList();

        if (configuredUrls.Count == 0)
        {
            throw new InvalidOperationException(
                "At least one HTTPS endpoint URL must be configured in Webhooks:EndpointUrls when webhooks are enabled.");
        }

        foreach (var rawUrl in configuredUrls)
        {
            if (!TryParseHttpsEndpoint(rawUrl, out _))
            {
                throw new InvalidOperationException(
                    $"Webhook endpoint URL '{rawUrl.Trim()}' is invalid or insecure. Only absolute https:// URLs are permitted.");
            }
        }
    }

    public async Task DispatchAsync(
        string eventType,
        object payload,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled || _options.EndpointUrls.Count == 0 || string.IsNullOrWhiteSpace(eventType))
        {
            return;
        }

        ValidateEnabledConfiguration(_options);

        var envelope = new
        {
            eventId = Guid.NewGuid().ToString("N"),
            eventType = eventType.Trim(),
            occurredAtUtc = DateTime.UtcNow,
            payload
        };

        var jsonBody = JsonSerializer.Serialize(envelope, JsonOptions);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var secret = _options.SigningSecret!.Trim();
        var signature = ComputeHmacSha256Signature(secret, timestamp, jsonBody);

        var client = _httpClientFactory.CreateClient(ClientName);
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 2, 30));

        foreach (var rawUrl in _options.EndpointUrls)
        {
            if (!TryParseHttpsEndpoint(rawUrl, out var uri) || uri == null)
            {
                continue;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, uri);
                req.Headers.Add("X-DSS-Event", envelope.eventType);
                req.Headers.Add("X-DSS-Event-Id", envelope.eventId);
                req.Headers.Add("X-DSS-Timestamp", timestamp);
                req.Headers.Add("X-DSS-Signature-256", signature);

                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                using var resp = await client.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "Webhook target {Endpoint} returned HTTP {StatusCode} for event {EventType}.",
                        uri.Host,
                        (int)resp.StatusCode,
                        envelope.eventType);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "Webhook delivery failed for {Endpoint} on event {EventType}.",
                    uri.Host,
                    envelope.eventType);
            }
        }
    }
}
