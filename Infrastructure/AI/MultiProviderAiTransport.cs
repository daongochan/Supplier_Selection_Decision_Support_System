using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Infrastructure.AI;

public class MultiProviderAiTransport : IAiCopilotTransport
{
    public const string ClientName = "AiCopilot";
    private const string DefaultGeminiModel = "gemini-4-hydrogen";

    private static readonly HashSet<string> GeminiDocumentMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf",
        "text/csv",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AiCopilotOptions _options;
    private readonly ILogger<MultiProviderAiTransport> _logger;

    public MultiProviderAiTransport(
        IHttpClientFactory httpClientFactory,
        IOptions<AiCopilotOptions> options,
        ILogger<MultiProviderAiTransport>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value ?? new AiCopilotOptions();
        _logger = logger ?? NullLogger<MultiProviderAiTransport>.Instance;
    }

    public string DescribeConfiguredMode()
    {
        var provider = ResolveProviderChoice("General", out var geminiKey, out var openAiEndpoint, out _);
        return provider switch
        {
            "Gemini" => string.IsNullOrWhiteSpace(geminiKey)
                ? "Deterministic Offline (Gemini key not configured)"
                : $"Gemini API ({NormalizeGeminiModel(_options.GeminiModel)})",
            "OpenAiCompatible" => $"OpenAI-Compatible ({ResolveOpenAiModel()}) @ {openAiEndpoint}",
            _ => "Built-in Analytical Copilot (Offline)"
        };
    }

    public async Task<AiTransportResponse> GenerateStructuredJsonAsync(
        AiTransportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var selectedProvider = ResolveProviderChoice(request.Purpose, out var geminiKey, out var openAiEndpoint, out var openAiKey);
        if (selectedProvider == "Deterministic")
        {
            return new AiTransportResponse
            {
                Success = false,
                ProviderName = "Built-in Analytical Copilot (Offline)",
                ModelName = "deterministic-dss-v1"
            };
        }

        if (selectedProvider == "Gemini")
        {
            if (string.IsNullOrWhiteSpace(geminiKey))
            {
                return new AiTransportResponse
                {
                    Success = false,
                    ProviderName = "Gemini API",
                    ModelName = NormalizeGeminiModel(_options.GeminiModel),
                    ErrorMessage = "Gemini API key is not configured (GEMINI_API_KEY)."
                };
            }

            return await SendGeminiInteractionAsync(request, geminiKey, cancellationToken);
        }

        if (selectedProvider == "OpenAiCompatible")
        {
            if (string.IsNullOrWhiteSpace(openAiEndpoint))
            {
                return new AiTransportResponse
                {
                    Success = false,
                    ProviderName = "OpenAI-Compatible LLM",
                    ModelName = ResolveOpenAiModel(),
                    ErrorMessage = "OpenAI-compatible endpoint is not configured."
                };
            }

            return await SendOpenAiCompatibleAsync(request, openAiEndpoint, openAiKey, cancellationToken);
        }

        return new AiTransportResponse
        {
            Success = false,
            ProviderName = "Built-in Analytical Copilot (Offline)",
            ModelName = "deterministic-dss-v1"
        };
    }

    public static string NormalizeGeminiModel(string? configuredModel)
    {
        if (string.IsNullOrWhiteSpace(configuredModel))
        {
            return DefaultGeminiModel;
        }

        var trimmed = configuredModel.Trim();
        if (trimmed.StartsWith("gemini-1.5-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("gemini-2.0-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("gemini-2.5-", StringComparison.OrdinalIgnoreCase))
        {
            return DefaultGeminiModel;
        }

        return trimmed;
    }

    private bool IsPurposeAllowed(string? purpose)
    {
        return (purpose ?? "General").Trim() switch
        {
            "DecisionBrief" => _options.EnableDecisionBrief,
            "OverrideDraft" => _options.EnableOverrideDraft,
            "RfqExtraction" => _options.EnableRfqExtraction,
            "AhpCoach" => _options.EnableAhpCoach,
            _ => true
        };
    }

    private string ResolveProviderChoice(string? purpose, out string? geminiKey, out string openAiEndpoint, out string? openAiKey)
    {
        geminiKey = !string.IsNullOrWhiteSpace(_options.GeminiApiKey)
            ? _options.GeminiApiKey.Trim()
            : Environment.GetEnvironmentVariable("GEMINI_API_KEY")?.Trim();

        openAiEndpoint = Environment.GetEnvironmentVariable("DSS_OPENAI_ENDPOINT")?.Trim()
            ?? _options.OpenAiCompatibleEndpoint?.Trim()
            ?? string.Empty;

        openAiKey = !string.IsNullOrWhiteSpace(_options.OpenAiCompatibleApiKey)
            ? _options.OpenAiCompatibleApiKey.Trim()
            : Environment.GetEnvironmentVariable("DSS_OPENAI_API_KEY")?.Trim();

        if (!_options.AllowExternalProviders || !IsPurposeAllowed(purpose))
        {
            return "Deterministic";
        }

        var configured = Environment.GetEnvironmentVariable("DSS_AI_PROVIDER")?.Trim()
            ?? _options.Provider?.Trim()
            ?? "Offline";

        if (configured.Equals("Deterministic", StringComparison.OrdinalIgnoreCase) ||
            configured.Equals("Offline", StringComparison.OrdinalIgnoreCase))
        {
            return "Deterministic";
        }

        if (configured.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
        {
            return "Gemini";
        }

        if (configured.Equals("OpenAiCompatible", StringComparison.OrdinalIgnoreCase) ||
            configured.Equals("Ollama", StringComparison.OrdinalIgnoreCase) ||
            configured.Equals("OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            return "OpenAiCompatible";
        }

        // Auto mode (only reachable when AllowExternalProviders == true AND purpose is enabled):
        if (!string.IsNullOrWhiteSpace(geminiKey))
        {
            return "Gemini";
        }

        if (_options.EnableOpenAiCompatibleInAutoMode ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DSS_OPENAI_ENDPOINT")) ||
            !string.IsNullOrWhiteSpace(openAiKey))
        {
            return "OpenAiCompatible";
        }

        return "Deterministic";
    }

    private string ResolveOpenAiModel()
    {
        return Environment.GetEnvironmentVariable("DSS_OPENAI_MODEL")?.Trim()
            ?? (string.IsNullOrWhiteSpace(_options.OpenAiCompatibleModel) ? "qwen2.5:7b" : _options.OpenAiCompatibleModel.Trim());
    }

    private async Task<AiTransportResponse> SendGeminiInteractionAsync(
        AiTransportRequest request,
        string apiKey,
        CancellationToken cancellationToken)
    {
        var model = NormalizeGeminiModel(_options.GeminiModel);
        var endpoint = string.IsNullOrWhiteSpace(_options.GeminiEndpoint)
            ? "https://generativelanguage.googleapis.com/v1/interactions"
            : _options.GeminiEndpoint.Trim();

        try
        {
            var payload = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["system_instruction"] = request.SystemInstruction,
                ["store"] = false
            };

            var binaryDocs = _options.AllowRawDocumentUpload
                ? request.Documents
                    .Where(d => d.RawBytes.Length > 0 && GeminiDocumentMimeTypes.Contains(d.MimeType))
                    .ToList()
                : new List<AiDocumentAttachment>();

            var promptText = _options.MinimizeExternalPayload && request.UserPrompt.Length > 12000
                ? request.UserPrompt[..12000]
                : request.UserPrompt;

            if (binaryDocs.Count > 0)
            {
                var inputBlocks = new List<object>();
                foreach (var doc in binaryDocs)
                {
                    inputBlocks.Add(new
                    {
                        type = "document",
                        data = Convert.ToBase64String(doc.RawBytes),
                        mime_type = doc.MimeType
                    });
                }
                inputBlocks.Add(new
                {
                    type = "text",
                    text = promptText
                });
                payload["input"] = inputBlocks;
            }
            else
            {
                payload["input"] = promptText;
            }

            if (request.JsonSchema.HasValue)
            {
                payload["response_format"] = new
                {
                    type = "text",
                    mime_type = "application/json",
                    schema = request.JsonSchema.Value
                };
            }

            var client = _httpClientFactory.CreateClient(ClientName);
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 120));

            using var msg = new HttpRequestMessage(HttpMethod.Post, endpoint);
            msg.Headers.Add("x-goog-api-key", apiKey);
            msg.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");

            using var resp = await client.SendAsync(msg, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Gemini Interactions API returned HTTP {StatusCode}.", (int)resp.StatusCode);
                return new AiTransportResponse
                {
                    Success = false,
                    ProviderName = "Gemini API",
                    ModelName = model,
                    ErrorMessage = $"Gemini API returned HTTP {(int)resp.StatusCode}."
                };
            }

            var extracted = ExtractTextFromGeminiInteractionJson(body);
            if (string.IsNullOrWhiteSpace(extracted))
            {
                return new AiTransportResponse
                {
                    Success = false,
                    ProviderName = "Gemini API",
                    ModelName = model,
                    ErrorMessage = "Gemini response did not contain a text output block."
                };
            }

            return new AiTransportResponse
            {
                Success = true,
                ProviderName = "Gemini API",
                ModelName = model,
                JsonText = StripMarkdownCodeFence(extracted)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Gemini Interactions request failed; falling back to built-in analytical engine.");
            return new AiTransportResponse
            {
                Success = false,
                ProviderName = "Gemini API",
                ModelName = model,
                ErrorMessage = ex.Message
            };
        }
    }

    private async Task<AiTransportResponse> SendOpenAiCompatibleAsync(
        AiTransportRequest request,
        string baseEndpoint,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        var model = ResolveOpenAiModel();
        var url = baseEndpoint.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseEndpoint
            : $"{baseEndpoint.TrimEnd('/')}/chat/completions";

        try
        {
            var sb = new StringBuilder(request.UserPrompt);
            foreach (var doc in request.Documents.Where(d => !string.IsNullOrWhiteSpace(d.ExtractedText)))
            {
                sb.AppendLine();
                sb.AppendLine($"--- DOCUMENT: {doc.FileName} ---");
                sb.AppendLine(doc.ExtractedText.Length > 12000 ? doc.ExtractedText[..12000] : doc.ExtractedText);
            }

            var payload = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["temperature"] = 0.2,
                ["messages"] = new object[]
                {
                    new { role = "system", content = request.SystemInstruction },
                    new { role = "user", content = sb.ToString() }
                }
            };

            if (request.JsonSchema.HasValue)
            {
                payload["response_format"] = new { type = "json_object" };
            }

            var client = _httpClientFactory.CreateClient(ClientName);
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 120));

            using var msg = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }
            msg.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");

            using var resp = await client.SendAsync(msg, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("OpenAI-compatible endpoint returned HTTP {StatusCode}.", (int)resp.StatusCode);
                return new AiTransportResponse
                {
                    Success = false,
                    ProviderName = "OpenAI-Compatible LLM",
                    ModelName = model,
                    ErrorMessage = $"LLM endpoint returned HTTP {(int)resp.StatusCode}."
                };
            }

            using var docJson = JsonDocument.Parse(body);
            if (!docJson.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return new AiTransportResponse
                {
                    Success = false,
                    ProviderName = "OpenAI-Compatible LLM",
                    ModelName = model,
                    ErrorMessage = "OpenAI-compatible response contained no choices."
                };
            }

            var firstChoice = choices[0];
            string? contentText = null;
            if (firstChoice.TryGetProperty("message", out var messageEl) &&
                messageEl.TryGetProperty("content", out var contentEl) &&
                contentEl.ValueKind == JsonValueKind.String)
            {
                contentText = contentEl.GetString();
            }

            if (string.IsNullOrWhiteSpace(contentText))
            {
                return new AiTransportResponse
                {
                    Success = false,
                    ProviderName = "OpenAI-Compatible LLM",
                    ModelName = model,
                    ErrorMessage = "OpenAI-compatible response message content was empty."
                };
            }

            return new AiTransportResponse
            {
                Success = true,
                ProviderName = "OpenAI-Compatible LLM",
                ModelName = model,
                JsonText = StripMarkdownCodeFence(contentText)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "OpenAI-compatible LLM request failed; falling back to built-in analytical engine.");
            return new AiTransportResponse
            {
                Success = false,
                ProviderName = "OpenAI-Compatible LLM",
                ModelName = model,
                ErrorMessage = ex.Message
            };
        }
    }

    internal static string? ExtractTextFromGeminiInteractionJson(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;

        if (root.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            var stepList = steps.EnumerateArray().ToList();
            for (var i = stepList.Count - 1; i >= 0; i--)
            {
                var step = stepList[i];
                var stepType = step.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String
                    ? tEl.GetString()
                    : null;

                if (string.Equals(stepType, "model_output", StringComparison.OrdinalIgnoreCase))
                {
                    var stepText = ExtractTextPartsFromContent(step);
                    if (!string.IsNullOrEmpty(stepText))
                    {
                        if (sb.Length > 0)
                        {
                            sb.Insert(0, "\n");
                        }
                        sb.Insert(0, stepText);
                    }
                }
                else if (sb.Length > 0)
                {
                    break;
                }
            }

            if (sb.Length > 0)
            {
                return sb.ToString();
            }
        }

        if (root.TryGetProperty("output_text", out var outputText) && outputText.ValueKind == JsonValueKind.String)
        {
            return outputText.GetString();
        }

        return null;
    }

    private static string ExtractTextPartsFromContent(JsonElement step)
    {
        if (!step.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var part in content.EnumerateArray())
        {
            var partType = part.TryGetProperty("type", out var pt) && pt.ValueKind == JsonValueKind.String
                ? pt.GetString()
                : null;
            if (string.Equals(partType, "text", StringComparison.OrdinalIgnoreCase) &&
                part.TryGetProperty("text", out var txt) &&
                txt.ValueKind == JsonValueKind.String)
            {
                sb.Append(txt.GetString());
            }
        }
        return sb.ToString();
    }

    private static string StripMarkdownCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = trimmed.IndexOf('\n');
            if (firstNewline >= 0)
            {
                trimmed = trimmed[(firstNewline + 1)..];
            }
            if (trimmed.EndsWith("```", StringComparison.Ordinal))
            {
                trimmed = trimmed[..^3];
            }
        }
        return trimmed.Trim();
    }
}
