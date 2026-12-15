using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Infrastructure.Webhooks;

public class WebhookOutboxService : IWebhookOutboxService
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ApplicationDbContext _context;
    private readonly IOptionsMonitor<WebhookOptions> _optionsMonitor;
    private readonly ILogger<WebhookOutboxService> _logger;

    public WebhookOutboxService(
        ApplicationDbContext context,
        IOptionsMonitor<WebhookOptions> optionsMonitor,
        ILogger<WebhookOutboxService>? logger = null)
    {
        _context = context;
        _optionsMonitor = optionsMonitor;
        _logger = logger ?? NullLogger<WebhookOutboxService>.Instance;
    }

    public static WebhookOutboxService CreateForOptions(
        ApplicationDbContext context,
        IOptions<WebhookOptions> options,
        ILogger<WebhookOutboxService>? logger = null) =>
        new(context, new StaticOptionsMonitor<WebhookOptions>(options.Value ?? new WebhookOptions()), logger);

    public static string ComputeDeterministicEventId(string eventType, string deterministicEventKey)
    {
        var input = $"{eventType.Trim().ToLowerInvariant()}:{deterministicEventKey.Trim()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return "evt_" + Convert.ToHexStringLower(hash)[..32];
    }

    public async Task<IReadOnlyList<WebhookOutboxMessage>> StageInCurrentTransactionAsync(
        string eventType,
        string deterministicEventKey,
        object payload,
        DateTime? occurredAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        var options = _optionsMonitor.CurrentValue ?? new WebhookOptions();
        if (!options.Enabled || string.IsNullOrWhiteSpace(eventType))
        {
            return Array.Empty<WebhookOutboxMessage>();
        }

        OutboundWebhookDispatcher.ValidateEnabledConfiguration(options);

        var normalizedEventType = eventType.Trim();
        var normalizedKey = string.IsNullOrWhiteSpace(deterministicEventKey)
            ? Guid.NewGuid().ToString("N")
            : deterministicEventKey.Trim();
        var eventId = ComputeDeterministicEventId(normalizedEventType, normalizedKey);
        var createdAtUtc = occurredAtUtc ?? DateTime.UtcNow;

        var envelope = new
        {
            eventId,
            eventType = normalizedEventType,
            occurredAtUtc = createdAtUtc,
            payload
        };

        var payloadJson = JsonSerializer.Serialize(envelope, JsonOptions);
        var maxAttempts = Math.Clamp(options.MaxAttempts, 1, 20);
        var staged = new List<WebhookOutboxMessage>();

        var distinctTargets = options.EndpointUrls
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var targetUrl in distinctTargets)
        {
            var existsLocally = _context.WebhookOutboxMessages.Local.Any(m =>
                string.Equals(m.EventId, eventId, StringComparison.Ordinal) &&
                string.Equals(m.TargetUrl, targetUrl, StringComparison.OrdinalIgnoreCase));

            if (existsLocally)
            {
                continue;
            }

            var existsInDb = await _context.WebhookOutboxMessages
                .AsNoTracking()
                .AnyAsync(m => m.EventId == eventId && m.TargetUrl == targetUrl, cancellationToken);

            if (existsInDb)
            {
                continue;
            }

            var row = new WebhookOutboxMessage
            {
                EventId = eventId,
                EventType = normalizedEventType,
                TargetUrl = targetUrl,
                PayloadJson = payloadJson,
                Status = "Pending",
                AttemptCount = 0,
                MaxAttempts = maxAttempts,
                NextAttemptAtUtc = createdAtUtc,
                CreatedAtUtc = createdAtUtc
            };

            _context.WebhookOutboxMessages.Add(row);
            staged.Add(row);
        }

        if (staged.Count > 0)
        {
            _logger.LogDebug(
                "Staged {Count} transactional webhook outbox record(s) for event {EventType} ({EventId}).",
                staged.Count,
                normalizedEventType,
                eventId);
        }

        return staged;
    }

    private sealed class StaticOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;
        public T Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
