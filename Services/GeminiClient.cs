using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Raconteur.Models;

namespace Raconteur.Services;

public sealed record SmartKeyTestResult(bool Ok, string Message, IReadOnlyList<string>? AvailableModels = null);

public enum GeminiFailureKind
{
    None,
    InvalidKey,
    QuotaExceeded,
    SafetyBlocked,
    InvalidResponse,
    NetworkOrTimeout
}

public sealed record GeminiDigestOutcome(bool Ok, HostDigest? Digest, GeminiFailureKind Failure);

public interface IGeminiClient
{
    Task<SmartKeyTestResult> TestKeyAsync(string apiKey, string model, CancellationToken ct = default);
    Task<GeminiDigestOutcome> GenerateDigestAsync(
        string apiKey,
        string model,
        Episode episode,
        IReadOnlyList<Comment> comments,
        CancellationToken ct = default);
}

/// <summary>
/// Direct browser-to-Google Generative Language API client.
/// Always sends the API key in the x-goog-api-key header (never in URLs or third-party servers).
/// </summary>
public sealed class GeminiClient(HttpClient http) : IGeminiClient
{
    private const string EndpointPrefix = "https://generativelanguage.googleapis.com/v1beta/models/";
    private const string ModelsListUrl = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100";
    private const int MaxStoryChars = 10000;
    private const int MaxCommentsSent = 40;
    private const int MaxCommentChars = 420;
    private const int MaxOpCommentChars = 750;

    private static readonly string[] ExcludedModelMarkers =
        ["-tts", "-image", "-live", "embedding", "robotics", "computer-use", "deep-research", "nano-banana", "transcribe"];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly object DigestSchema = new
    {
        type = "object",
        properties = new
        {
            commentsSummary = new
            {
                type = "string",
                description = "A natural 2-4 sentence spoken synthesis gathering what the comments suggested: theories, advice, verdicts, explanations, corrections, and notable reactions. Do NOT recap or summarize the main story post. Plain text only, no markdown."
            },
            opStatus = new
            {
                type = "string",
                description = "Up-to-date details on the current state of the OP based on OP's comments, updates, edits, or follow-ups (what happened next, how OP is doing now, or clarifications). If OP has not posted any updates or comments, state that clearly in one short sentence. Plain text only, no markdown."
            },
            commentPicks = new
            {
                type = "array",
                description = "Up to 8 top-level comment IDs ordered from best to worst that add the most storytelling value after the main post (OP updates, follow-up context, compelling theories, or vivid reactions), each with a brief reason.",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        commentId = new { type = "string" },
                        reason = new { type = "string" }
                    },
                    required = new[] { "commentId", "reason" }
                }
            }
        },
        required = new[] { "commentsSummary", "opStatus", "commentPicks" }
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
            HttpStatusCode lastStatus = 0;
            ApiErrorDto? apiError = null;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
                req.Content = JsonContent.Create(new
                {
                    contents = new[]
                    {
                        new { role = "user", parts = new[] { new { text = "Reply with OK." } } }
                    },
                    generationConfig = new
                    {
                        maxOutputTokens = 64
                    }
                }, options: JsonOpts);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var res = await http.SendAsync(req, timeout.Token);
                lastStatus = res.StatusCode;

                if (res.IsSuccessStatusCode)
                {
                    var body = await res.Content.ReadFromJsonAsync<GenerateResponse>(JsonOpts, timeout.Token);
                    if (body?.PromptFeedback?.BlockReason is not null)
                        return new SmartKeyTestResult(false, "Request was blocked by safety filters.");
                    return new SmartKeyTestResult(true, $"Key verified with {cleanModel}.");
                }

                apiError = await TryReadErrorAsync(res, timeout.Token);
                if (attempt == 0 && res.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
                {
                    await Task.Delay(700, ct);
                    continue;
                }
                break;
            }

            if (lastStatus is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new SmartKeyTestResult(false, "API key or model was rejected by Google AI Studio.");

            if (lastStatus == (HttpStatusCode)429)
                return new SmartKeyTestResult(false, "Quota exceeded for this key. Try again later.");

            // Check /v1beta/models to verify key validity and surface text-capable model IDs for this key.
            var available = await TryListAvailableModelsAsync(cleanKey, ct);
            if (available.KeyValid)
            {
                var detail = string.IsNullOrWhiteSpace(apiError?.Message)
                    ? $"HTTP {(int)lastStatus}"
                    : ClampText(apiError.Message, 140).TrimEnd('.');
                var picked = available.Models.Take(5).ToList();
                var suggestion = picked.Count > 0
                    ? $" Pick an available model below ({string.Join(", ", picked)})."
                    : "";
                return new SmartKeyTestResult(
                    false,
                    $"Key is valid, but \"{cleanModel}\" failed: {detail}.{suggestion}",
                    picked);
            }

            return lastStatus == HttpStatusCode.NotFound
                ? new SmartKeyTestResult(false, $"Model \"{cleanModel}\" was not found.")
                : new SmartKeyTestResult(false, $"Google AI Studio returned a temporary error (HTTP {(int)lastStatus}). Try again.");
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

    public async Task<GeminiDigestOutcome> GenerateDigestAsync(
        string apiKey,
        string model,
        Episode episode,
        IReadOnlyList<Comment> comments,
        CancellationToken ct = default)
    {
        var cleanKey = apiKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(cleanKey))
            return new GeminiDigestOutcome(false, null, GeminiFailureKind.InvalidKey);

        var cleanModel = SmartSettingsService.NormalizeModel(model);
        var url = $"{EndpointPrefix}{Uri.EscapeDataString(cleanModel)}:generateContent";

        var cappedComments = CapComments(comments);
        var topLevelIds = comments
            .Where(c => c.Depth == 0)
            .Select(c => c.Id)
            .ToHashSet(StringComparer.Ordinal);

        var prompt = BuildPrompt(episode, cappedComments);

        try
        {
            HttpResponseMessage? successRes = null;
            HttpStatusCode lastStatus = 0;
            ApiErrorDto? lastError = null;
            var useLegacySchemaField = false;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
                object generationConfig = useLegacySchemaField
                    ? new
                    {
                        responseMimeType = "application/json",
                        responseSchema = DigestSchema,
                        maxOutputTokens = 4096
                    }
                    : new
                    {
                        responseMimeType = "application/json",
                        responseJsonSchema = DigestSchema,
                        maxOutputTokens = 4096
                    };

                req.Content = JsonContent.Create(new
                {
                    systemInstruction = new
                    {
                        parts = new[]
                        {
                            new
                            {
                                text = "You are a concise, natural audio podcast host speaking right after the main Reddit story ends. Do NOT recap or retell the main story — the listener just heard it. Instead: (1) gather what the comments suggested (theories, verdicts, advice, corrections, notable reactions), (2) report up-to-date details on the current state of the OP from OP's comments/updates/edits, and (3) select the top-level comments that best continue or enrich the storytelling after the main post. Write plain spoken English with no markdown, bullet characters, or asterisks. Return valid JSON matching the schema."
                            }
                        }
                    },
                    contents = new[]
                    {
                        new { role = "user", parts = new[] { new { text = prompt } } }
                    },
                    generationConfig
                }, options: JsonOpts);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var res = await http.SendAsync(req, timeout.Token);
                lastStatus = res.StatusCode;

                if (res.IsSuccessStatusCode)
                {
                    successRes = res;
                    break;
                }

                lastError = await TryReadErrorAsync(res, timeout.Token);
                res.Dispose();
                var keyRejected = lastError?.Message?.Contains("API key", StringComparison.OrdinalIgnoreCase) == true;
                if (attempt == 0 && !useLegacySchemaField && lastStatus == HttpStatusCode.BadRequest && !keyRejected)
                {
                    useLegacySchemaField = true;
                    continue;
                }
                if (attempt == 0 && lastStatus is HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
                {
                    await Task.Delay(700, ct);
                    continue;
                }
                break;
            }

            if (successRes is null)
            {
                var keyError400 = lastStatus == HttpStatusCode.BadRequest
                    && lastError?.Message?.Contains("API key", StringComparison.OrdinalIgnoreCase) == true;
                var failure = keyError400 || lastStatus is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? GeminiFailureKind.InvalidKey
                    : lastStatus == (HttpStatusCode)429
                    ? GeminiFailureKind.QuotaExceeded
                    : lastStatus is HttpStatusCode.BadRequest or HttpStatusCode.NotFound
                    ? GeminiFailureKind.InvalidResponse
                    : GeminiFailureKind.NetworkOrTimeout;
                return new GeminiDigestOutcome(false, null, failure);
            }

            using (successRes)
            {
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                var body = await successRes.Content.ReadFromJsonAsync<GenerateResponse>(JsonOpts, readTimeout.Token);
                if (body is null)
                    return new GeminiDigestOutcome(false, null, GeminiFailureKind.InvalidResponse);

                if (!string.IsNullOrWhiteSpace(body.PromptFeedback?.BlockReason))
                    return new GeminiDigestOutcome(false, null, GeminiFailureKind.SafetyBlocked);

                var candidate = body.Candidates?.FirstOrDefault();
                if (candidate is null)
                    return new GeminiDigestOutcome(false, null, GeminiFailureKind.InvalidResponse);

                if (IsSafetyFinishReason(candidate.FinishReason))
                    return new GeminiDigestOutcome(false, null, GeminiFailureKind.SafetyBlocked);

                var rawJson = ExtractJsonText(candidate);
                if (string.IsNullOrWhiteSpace(rawJson))
                    return new GeminiDigestOutcome(false, null, GeminiFailureKind.InvalidResponse);

                var parsed = JsonSerializer.Deserialize<DigestPayloadDto>(rawJson, JsonOpts);
                if (parsed is null || string.IsNullOrWhiteSpace(parsed.CommentsSummary) || string.IsNullOrWhiteSpace(parsed.OpStatus))
                    return new GeminiDigestOutcome(false, null, GeminiFailureKind.InvalidResponse);

                var picks = ValidatePicks(parsed.CommentPicks, topLevelIds);
                var digest = new HostDigest
                {
                    EpisodeId = episode.Id,
                    CommentsSummary = ClampText(parsed.CommentsSummary, 1400),
                    OpStatus = ClampText(parsed.OpStatus, 1000),
                    Picks = picks,
                    IsAiGenerated = true,
                    Model = cleanModel,
                    GeneratedAt = DateTimeOffset.UtcNow
                };

                return new GeminiDigestOutcome(true, digest, GeminiFailureKind.None);
            }
        }
        catch (JsonException)
        {
            return new GeminiDigestOutcome(false, null, GeminiFailureKind.InvalidResponse);
        }
        catch (Exception)
        {
            return new GeminiDigestOutcome(false, null, GeminiFailureKind.NetworkOrTimeout);
        }
    }

    private async Task<ApiErrorDto?> TryReadErrorAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            var err = await res.Content.ReadFromJsonAsync<ErrorEnvelope>(JsonOpts, ct);
            return err?.Error;
        }
        catch
        {
            return null;
        }
    }

    private async Task<(bool KeyValid, List<string> Models)> TryListAvailableModelsAsync(string cleanKey, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ModelsListUrl);
            req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var res = await http.SendAsync(req, timeout.Token);
            if (!res.IsSuccessStatusCode) return (false, new());

            var payload = await res.Content.ReadFromJsonAsync<ModelsListResponse>(JsonOpts, timeout.Token);
            var ids = payload?.Models?
                .Where(m => m.SupportedGenerationMethods?.Contains("generateContent", StringComparer.OrdinalIgnoreCase) == true)
                .Select(m => SmartSettingsService.NormalizeModel(m.Name))
                .Where(IsTextDigestCandidate)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(ModelPriority)
                .ToList() ?? new();
            return (true, ids);
        }
        catch
        {
            return (false, new());
        }
    }

    private static bool IsTextDigestCandidate(string id)
    {
        if (!id.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var marker in ExcludedModelMarkers)
        {
            if (id.Contains(marker, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static int ModelPriority(string id) =>
        id.Equals("gemini-flash-lite-latest", StringComparison.OrdinalIgnoreCase) ? 100
        : id.Contains("flash-lite", StringComparison.OrdinalIgnoreCase) ? 90
        : id.Equals("gemini-flash-latest", StringComparison.OrdinalIgnoreCase) ? 85
        : id.Contains("flash", StringComparison.OrdinalIgnoreCase) ? 80
        : id.Contains("hydrogen", StringComparison.OrdinalIgnoreCase) ? 70
        : 10;

    internal static string BuildPrompt(Episode episode, IReadOnlyList<Comment> comments)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Title: {episode.Title}");
        sb.AppendLine($"OP Author: {episode.Author}");
        sb.AppendLine();
        sb.AppendLine("Story context (DO NOT recap this story — use it only to understand the comments and OP updates):");
        sb.AppendLine(TruncateStory(episode.Paragraphs));
        sb.AppendLine();
        sb.AppendLine($"Comments ({comments.Count} shown):");

        if (comments.Count == 0)
        {
            sb.AppendLine("(No comments available yet. State briefly in commentsSummary and opStatus that no comments or OP updates are posted yet, and return an empty commentPicks array.)");
        }
        else
        {
            foreach (var c in comments)
            {
                var flags = new List<string>();
                if (c.IsOP) flags.Add("OP");
                if (c.IsUpdate) flags.Add("UPDATE");
                if (c.Depth > 0) flags.Add("REPLY");
                var flagLabel = flags.Count > 0 ? $" [{string.Join(",", flags)}]" : "";
                var cap = c.IsOP || c.IsUpdate ? MaxOpCommentChars : MaxCommentChars;
                var snippet = ClampText(c.Text.Replace('\n', ' ').Trim(), cap);
                sb.AppendLine($"- id={c.Id} author={c.Author} score={c.Score}{flagLabel}: {snippet}");
            }
            sb.AppendLine();
            sb.AppendLine("Only choose commentId values from top-level comments (entries without [REPLY]) for commentPicks, prioritizing those that add the best storytelling follow-up after the main story.");
        }

        return sb.ToString();
    }

    private static string TruncateStory(IReadOnlyList<string> paragraphs)
    {
        if (paragraphs.Count == 0) return "(Story body unavailable.)";
        var full = string.Join("\n\n", paragraphs);
        if (full.Length <= MaxStoryChars) return full;

        var headLen = (int)(MaxStoryChars * 0.55);
        var tailLen = MaxStoryChars - headLen - 40;
        var head = full[..headLen].TrimEnd();
        var tail = full[^tailLen..].TrimStart();
        return $"{head}\n\n[...middle section truncated for length...]\n\n{tail}";
    }

    private static List<Comment> CapComments(IReadOnlyList<Comment> comments)
    {
        if (comments.Count <= MaxCommentsSent) return comments.ToList();

        var result = new List<Comment>(MaxCommentsSent);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Prioritize OP updates and OP replies so current state of OP is always captured, then top-scored threads.
        foreach (var c in comments
            .OrderByDescending(c => c.IsUpdate ? 2 : c.IsOP ? 1 : 0)
            .ThenBy(c => c.Depth)
            .ThenByDescending(c => c.Score))
        {
            if (seen.Add(c.Id))
            {
                result.Add(c);
                if (result.Count >= MaxCommentsSent) break;
            }
        }
        return result;
    }

    private static List<CommentPick> ValidatePicks(List<CommentPickDto>? rawPicks, HashSet<string> topLevelIds)
    {
        var list = new List<CommentPick>();
        if (rawPicks is null || rawPicks.Count == 0 || topLevelIds.Count == 0) return list;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in rawPicks)
        {
            var id = item?.CommentId?.Trim();
            if (string.IsNullOrEmpty(id) || !topLevelIds.Contains(id) || !seen.Add(id))
                continue;

            var reason = string.IsNullOrWhiteSpace(item?.Reason) ? "Adds to the story" : ClampText(item.Reason, 120);
            list.Add(new CommentPick(id, reason));
            if (list.Count >= 8) break;
        }
        return list;
    }

    private static string? ExtractJsonText(CandidateDto candidate)
    {
        var parts = candidate.Content?.Parts;
        if (parts is null || parts.Count == 0) return null;

        var text = string.Concat(parts.Where(p => p.Thought != true && !string.IsNullOrWhiteSpace(p.Text)).Select(p => p.Text));
        text = text.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            if (firstNewline > 0) text = text[(firstNewline + 1)..];
            if (text.EndsWith("```", StringComparison.Ordinal)) text = text[..^3];
            text = text.Trim();
        }
        return text;
    }

    private static bool IsSafetyFinishReason(string? reason) =>
        reason is "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII";

    private static string ClampText(string text, int maxLen)
    {
        var clean = text.Trim();
        return clean.Length <= maxLen ? clean : clean[..(maxLen - 1)].TrimEnd() + "…";
    }

    private sealed class GenerateResponse
    {
        public List<CandidateDto>? Candidates { get; set; }
        public PromptFeedbackDto? PromptFeedback { get; set; }
    }

    private sealed class CandidateDto
    {
        public ContentDto? Content { get; set; }
        public string? FinishReason { get; set; }
    }

    private sealed class ContentDto
    {
        public List<PartDto>? Parts { get; set; }
    }

    private sealed class PartDto
    {
        public string? Text { get; set; }
        public bool? Thought { get; set; }
    }

    private sealed class PromptFeedbackDto
    {
        public string? BlockReason { get; set; }
    }

    private sealed class DigestPayloadDto
    {
        public string? CommentsSummary { get; set; }
        public string? OpStatus { get; set; }
        public List<CommentPickDto>? CommentPicks { get; set; }
    }

    private sealed class CommentPickDto
    {
        public string? CommentId { get; set; }
        public string? Reason { get; set; }
    }

    private sealed class ErrorEnvelope
    {
        public ApiErrorDto? Error { get; set; }
    }

    private sealed class ApiErrorDto
    {
        public string? Status { get; set; }
        public string? Message { get; set; }
    }

    private sealed class ModelsListResponse
    {
        public List<ModelInfoDto>? Models { get; set; }
    }

    private sealed class ModelInfoDto
    {
        public string? Name { get; set; }
        public List<string>? SupportedGenerationMethods { get; set; }
    }
}
