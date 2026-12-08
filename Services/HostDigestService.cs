using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Raconteur.Helpers;
using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Orchestrates Smart mode (Gemini BYOK) with browser localStorage caching and
/// silent fallback to deterministic non-AI comment/OP host synthesis.
/// </summary>
public sealed partial class HostDigestService(
    ISmartSettingsService smart,
    IGeminiClient gemini,
    IDomInterop dom,
    IToastService toasts) : IHostDigestService
{
    private const string CacheStorageKey = "raconteur.smart.cache.v2";
    private const int MaxStoredEntries = 20;

    private static readonly string[] TheoryWords = ["theory", "think", "maybe", "probably", "sounds like", "guess", "bet", "wonder"];
    private static readonly string[] SuggestionWords = ["suggest", "should", "recommend", "advice", "try", "update", "call", "check", "leave", "get out"];
    private static readonly string[] CorrectionWords = ["actually", "correction", "fyi", "clarify", "note that", "careful", "fake", "misleading"];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ConcurrentDictionary<string, HostDigest> _memory = new();
    private readonly ConcurrentDictionary<string, Task> _inFlight = new();
    private readonly ConcurrentDictionary<string, byte> _attempted = new();
    private readonly HashSet<string> _toastedFailures = new();
    private List<CachedDigestEntry> _stored = new();
    private bool _cacheLoaded;

    public event Action? Changed;

    public bool IsHostActive => smart.HasKey;

    public async Task EnsureCacheLoadedAsync()
    {
        if (_cacheLoaded) return;
        var raw = await dom.GetStorageAsync(CacheStorageKey);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<CachedDigestEntry>>(raw, JsonOpts);
                if (parsed is not null)
                {
                    _stored = parsed
                        .Where(e => !string.IsNullOrWhiteSpace(e.EpisodeId)
                            && !string.IsNullOrWhiteSpace(e.CommentsSummary)
                            && !string.IsNullOrWhiteSpace(e.OpStatus))
                        .Take(MaxStoredEntries)
                        .ToList();
                }
            }
            catch
            {
                _stored = new();
            }
        }
        _cacheLoaded = true;
        HydrateForCurrentModel();
    }

    public HostDigest? GetDigest(string episodeId)
    {
        if (!smart.HasKey) return null;
        if (_memory.TryGetValue(episodeId, out var digest))
        {
            if (!digest.IsAiGenerated || string.Equals(digest.Model, smart.Model, StringComparison.Ordinal))
                return digest;
        }
        return FindStoredDigest(episodeId, smart.Model);
    }

    public void PrepareInBackground(Episode episode, IReadOnlyList<Comment> comments)
    {
        if (!smart.HasKey) return;
        var apiKey = smart.ApiKey;
        var model = smart.Model;
        if (string.IsNullOrWhiteSpace(apiKey)) return;

        var cacheKey = $"{episode.Id}|{model}";
        if (_attempted.ContainsKey(cacheKey)) return;
        if (_memory.TryGetValue(episode.Id, out var existing) && existing.IsAiGenerated &&
            string.Equals(existing.Model, model, StringComparison.Ordinal))
        {
            return;
        }
        if (_inFlight.ContainsKey(cacheKey)) return;

        var task = RunAsync();
        if (!_inFlight.TryAdd(cacheKey, task)) return;

        async Task RunAsync()
        {
            try
            {
                await EnsureCacheLoadedAsync();

                var persisted = FindStoredDigest(episode.Id, model);
                if (persisted is not null)
                {
                    _memory[episode.Id] = persisted;
                    _attempted.TryAdd(cacheKey, 0);
                    Changed?.Invoke();
                    return;
                }

                var outcome = await gemini.GenerateDigestAsync(apiKey, model, episode, comments);
                _attempted.TryAdd(cacheKey, 0);

                if (outcome.Ok && outcome.Digest is not null)
                {
                    _memory[episode.Id] = outcome.Digest;
                    await PersistAiDigestAsync(outcome.Digest);
                    Changed?.Invoke();
                    return;
                }

                // Silent fallback to deterministic non-AI host mode + one small friendly toast.
                _memory[episode.Id] = CreateFallbackModel(episode, comments);
                Changed?.Invoke();

                if (_toastedFailures.Add(cacheKey))
                {
                    var msg = outcome.Failure switch
                    {
                        GeminiFailureKind.InvalidKey => "Smart mode key rejected — using standard host.",
                        GeminiFailureKind.QuotaExceeded => "Smart mode quota reached — using standard host.",
                        GeminiFailureKind.SafetyBlocked => "Smart mode skipped for this story — using standard host.",
                        _ => "Smart mode unavailable — using standard host."
                    };
                    toasts.Show(msg);
                }
            }
            catch
            {
                _attempted.TryAdd(cacheKey, 0);
                _memory[episode.Id] = CreateFallbackModel(episode, comments);
                Changed?.Invoke();
                if (_toastedFailures.Add(cacheKey))
                    toasts.Show("Smart mode unavailable — using standard host.");
            }
            finally
            {
                _inFlight.TryRemove(cacheKey, out _);
            }
        }
    }

    public async Task WaitIfInFlightAsync(string episodeId, TimeSpan maxWait)
    {
        if (!smart.HasKey) return;
        var cacheKey = $"{episodeId}|{smart.Model}";
        if (!_inFlight.TryGetValue(cacheKey, out var task)) return;

        try
        {
            await Task.WhenAny(task, Task.Delay(maxWait));
        }
        catch
        {
            // RunAsync handles its own errors and fallback.
        }
    }

    public void ClearCache(string? episodeId = null)
    {
        if (episodeId is null)
        {
            _memory.Clear();
            _inFlight.Clear();
            _attempted.Clear();
            _toastedFailures.Clear();
            _stored.Clear();
            _ = dom.RemoveStorageAsync(CacheStorageKey);
        }
        else
        {
            _memory.TryRemove(episodeId, out _);
            foreach (var k in _attempted.Keys.Where(k => k.StartsWith(episodeId + "|", StringComparison.Ordinal)).ToList())
                _attempted.TryRemove(k, out _);
            _stored.RemoveAll(e => e.EpisodeId == episodeId);
            _ = SaveStoredAsync();
        }
        Changed?.Invoke();
    }

    public HostDigest BuildFallback(Episode episode, IReadOnlyList<Comment> comments)
    {
        if (_memory.TryGetValue(episode.Id, out var existing) && !existing.IsAiGenerated)
            return existing;

        var result = CreateFallbackModel(episode, comments);
        if (smart.HasKey)
            _memory.TryAdd(episode.Id, result);
        return result;
    }

    private static HostDigest CreateFallbackModel(Episode episode, IReadOnlyList<Comment> comments) => new()
    {
        EpisodeId = episode.Id,
        CommentsSummary = BuildCommentsSummary(comments),
        OpStatus = BuildOpStatus(episode, comments),
        Picks = BuildHeuristicPicks(comments),
        IsAiGenerated = false,
        Model = null,
        GeneratedAt = DateTimeOffset.UtcNow
    };

    private void HydrateForCurrentModel()
    {
        if (!smart.HasKey) return;
        foreach (var entry in _stored.Where(e => string.Equals(e.Model, smart.Model, StringComparison.Ordinal)))
        {
            _memory.TryAdd(entry.EpisodeId, entry.ToModel());
        }
    }

    private HostDigest? FindStoredDigest(string episodeId, string model)
    {
        var match = _stored.FirstOrDefault(e =>
            e.EpisodeId == episodeId && string.Equals(e.Model, model, StringComparison.Ordinal));
        if (match is null) return null;
        var modelObj = match.ToModel();
        _memory[episodeId] = modelObj;
        return modelObj;
    }

    private async Task PersistAiDigestAsync(HostDigest digest)
    {
        if (!digest.IsAiGenerated || string.IsNullOrWhiteSpace(digest.Model)) return;
        _stored.RemoveAll(e =>
            e.EpisodeId == digest.EpisodeId && string.Equals(e.Model, digest.Model, StringComparison.Ordinal));
        _stored.Insert(0, CachedDigestEntry.FromModel(digest));
        if (_stored.Count > MaxStoredEntries)
            _stored.RemoveRange(MaxStoredEntries, _stored.Count - MaxStoredEntries);
        await SaveStoredAsync();
    }

    private Task SaveStoredAsync() =>
        dom.SetStorageAsync(CacheStorageKey, JsonSerializer.Serialize(_stored, JsonOpts));

    internal static string BuildCommentsSummary(IReadOnlyList<Comment> comments)
    {
        if (comments.Count == 0)
            return "No listener comments have been posted yet for this episode.";

        var topLevel = comments.Where(c => c.Depth == 0).OrderByDescending(c => c.Score).ToList();
        var nonOpTop = topLevel.Where(c => !c.IsOP && !c.IsUpdate).ToList();
        var suggestions = nonOpTop.Where(c => ContainsAny(c.Text, SuggestionWords)).ToList();
        var theories = nonOpTop.Where(c => ContainsAny(c.Text, TheoryWords)).ToList();
        var corrections = nonOpTop.Where(c => ContainsAny(c.Text, CorrectionWords)).ToList();

        var parts = new List<string>
        {
            $"{comments.Count} {(comments.Count == 1 ? "comment" : "comments")} across {topLevel.Count} top-level threads."
        };

        var primary = suggestions.FirstOrDefault() ?? nonOpTop.FirstOrDefault() ?? topLevel.FirstOrDefault();
        if (primary is not null)
        {
            var verb = suggestions.Contains(primary) ? "suggested" : "noted";
            parts.Add($"Top commenter {NarrationText.Spoken(primary.Author)} {verb}: {SummarizeSnippet(primary.Text, 170)}");
        }

        var secondary = theories.FirstOrDefault(c => c.Id != primary?.Id)
            ?? corrections.FirstOrDefault(c => c.Id != primary?.Id);
        if (secondary is not null)
        {
            var prefix = corrections.Contains(secondary) ? "Another clarification" : "Another listener theory";
            parts.Add($"{prefix} from {NarrationText.Spoken(secondary.Author)}: {SummarizeSnippet(secondary.Text, 150)}");
        }

        return string.Join(" ", parts);
    }

    internal static string BuildOpStatus(Episode episode, IReadOnlyList<Comment> comments)
    {
        var opComments = comments
            .Where(c => c.IsUpdate || c.IsOP)
            .OrderByDescending(c => c.IsUpdate)
            .ThenBy(c => c.Mins) // most recent first
            .ThenByDescending(c => c.Score)
            .ToList();

        if (opComments.Count > 0)
        {
            var latest = opComments[0];
            var sb = new StringBuilder();
            sb.Append(latest.IsUpdate ? "Latest OP update: " : "OP followed up in the comments: ");
            sb.Append(SummarizeSnippet(latest.Text, 240));
            if (opComments.Count > 1)
                sb.Append($" ({opComments.Count - 1} earlier OP {(opComments.Count == 2 ? "reply" : "replies")} in the thread.)");
            return sb.ToString();
        }

        var postUpdate = episode.Paragraphs.LastOrDefault(p =>
            p.Contains("update:", StringComparison.OrdinalIgnoreCase) ||
            p.Contains("edit:", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(postUpdate))
            return $"From the post's closing note: {SummarizeSnippet(postUpdate, 220)}";

        return "OP has not posted any follow-up updates in the comments yet.";
    }

    internal static IReadOnlyList<CommentPick> BuildHeuristicPicks(IReadOnlyList<Comment> comments)
    {
        var replyCounts = comments
            .Where(c => !string.IsNullOrEmpty(c.ParentId))
            .GroupBy(c => c.ParentId!)
            .ToDictionary(g => g.Key, g => g.Count());

        return comments
            .Where(c => c.Depth == 0)
            .OrderByDescending(c => c.IsUpdate ? 2 : c.IsOP ? 1 : 0)
            .ThenByDescending(c => c.Score + replyCounts.GetValueOrDefault(c.Id) * 5)
            .Take(8)
            .Select(c =>
            {
                var reason = c.IsUpdate ? "OP update"
                    : c.IsOP ? "OP follow-up"
                    : replyCounts.GetValueOrDefault(c.Id) >= 2 ? "Deepens the thread"
                    : "Top listener insight";
                return new CommentPick(c.Id, reason);
            })
            .ToList();
    }

    private static string SummarizeSnippet(string text, int maxLen)
    {
        var clean = CollapseSpace(text);
        var first = SentenceSplitRegex().Split(clean).FirstOrDefault()?.Trim() ?? clean;
        var chosen = first.Length >= 24 ? first : clean;
        return TruncateClean(chosen, maxLen);
    }

    private static string TruncateClean(string text, int maxLen)
    {
        if (text.Length <= maxLen) return EndsSentence(text) ? text : text + ".";
        var slice = text[..(maxLen - 1)];
        var lastSpace = slice.LastIndexOf(' ');
        if (lastSpace > maxLen / 2) slice = slice[..lastSpace];
        return slice.TrimEnd(',', ';', ':', '.', ' ') + "…";
    }

    private static bool ContainsAny(string text, string[] words)
    {
        foreach (var w in words)
        {
            if (text.Contains(w, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string CollapseSpace(string s) => WhitespaceRegex().Replace(s, " ").Trim();
    private static bool EndsSentence(string s) => s.Length > 0 && ".!?…".Contains(s[^1]);

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplitRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    private sealed class CachedDigestEntry
    {
        public string EpisodeId { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string CommentsSummary { get; set; } = string.Empty;
        public string OpStatus { get; set; } = string.Empty;
        public List<CachedPick> Picks { get; set; } = new();
        public DateTimeOffset GeneratedAt { get; set; }

        public HostDigest ToModel() => new()
        {
            EpisodeId = EpisodeId,
            Model = Model,
            CommentsSummary = CommentsSummary,
            OpStatus = OpStatus,
            Picks = Picks.Select(p => new CommentPick(p.CommentId, p.Reason)).ToList(),
            IsAiGenerated = true,
            GeneratedAt = GeneratedAt
        };

        public static CachedDigestEntry FromModel(HostDigest d) => new()
        {
            EpisodeId = d.EpisodeId,
            Model = d.Model ?? SmartSettingsService.DefaultModel,
            CommentsSummary = d.CommentsSummary,
            OpStatus = d.OpStatus,
            Picks = d.Picks.Select(p => new CachedPick { CommentId = p.CommentId, Reason = p.Reason }).ToList(),
            GeneratedAt = d.GeneratedAt
        };
    }

    private sealed class CachedPick
    {
        public string CommentId { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
    }
}
