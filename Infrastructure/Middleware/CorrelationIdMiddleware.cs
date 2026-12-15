using System.Diagnostics;
using System.Text.RegularExpressions;

namespace SupplierSelectionDSS.Infrastructure.Middleware;

public partial class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";

    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    [GeneratedRegex(@"^[A-Za-z0-9._:\-]{1,64}$", RegexOptions.Compiled)]
    private static partial Regex SafeCorrelationPattern();

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[HeaderName].FirstOrDefault()?.Trim();
        var correlationId = !string.IsNullOrWhiteSpace(incoming) && SafeCorrelationPattern().IsMatch(incoming)
            ? incoming
            : (Activity.Current?.Id ?? Guid.NewGuid().ToString("N"));

        context.TraceIdentifier = correlationId;
        context.Items[HeaderName] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (_logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            await _next(context);
        }
    }
}
