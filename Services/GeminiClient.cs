using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Raconteur.Services;

public sealed record SmartKeyTestResult(bool Ok, string Message);

public interface IGeminiClient
{
    Task<SmartKeyTestResult> TestKeyAsync(string apiKey, string model, CancellationToken ct = default);
}

/// <summary>
/// Direct browser-to-Google Generative Language API client.
/// Always sends the API key in the x-goog-api-key header (never in URLs or third-party servers).
/// </summary>
public sealed class GeminiClient(HttpClient http) : IGeminiClient
{
    private const string EndpointPrefix = "https://generativelanguage.googleapis.com/v1beta/models/";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<SmartKeyTestResult> TestKeyAsync(string apiKey, string model, CancellationToken ct = default)
    {
        var cleanKey = apiKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(cleanKey))
            return new SmartKeyTestResult(false, "Enter an API key first.");

        if (!SmartSettingsService.IsValidModelSlug(model))
            return new SmartKeyTestResult(false, "Enter a valid Gemini model ID.");

        var cleanModel = SmartSettingsService.NormalizeModel(model);
        var url = $"{EndpointPrefix}{Uri.EscapeDataString(cleanModel)}:generateContent";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
            req.Content = JsonContent.Create(new
            {
                contents = new[]
                {
                    new { parts = new[] { new { text = "Reply with OK." } } }
                },
                generationConfig = new
                {
                    maxOutputTokens = 16
                }
            }, options: JsonOpts);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var res = await http.SendAsync(req, timeout.Token);

            if (res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadFromJsonAsync<GenerateResponse>(JsonOpts, timeout.Token);
                if (body?.PromptFeedback?.BlockReason is not null)
                    return new SmartKeyTestResult(false, "Request was blocked by safety filters.");
                return new SmartKeyTestResult(true, $"Key verified with {cleanModel}.");
            }

            return res.StatusCode switch
            {
                HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new SmartKeyTestResult(false, "API key or model was rejected by Google AI Studio."),
                HttpStatusCode.NotFound =>
                    new SmartKeyTestResult(false, $"Model \"{cleanModel}\" was not found."),
                (HttpStatusCode)429 =>
                    new SmartKeyTestResult(false, "Quota exceeded for this key. Try again later."),
                _ =>
                    new SmartKeyTestResult(false, "Google AI Studio returned a temporary error. Try again.")
            };
        }
        catch (OperationCanceledException)
        {
            return new SmartKeyTestResult(false, "Timed out reaching Google AI Studio.");
        }
        catch (Exception)
        {
            return new SmartKeyTestResult(false, "Couldn't reach Google AI Studio. Check your connection.");
        }
    }

    private sealed class GenerateResponse
    {
        public PromptFeedbackDto? PromptFeedback { get; set; }
    }

    private sealed class PromptFeedbackDto
    {
        public string? BlockReason { get; set; }
    }
}
