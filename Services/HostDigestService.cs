using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Raconteur.Helpers;
using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Orchestrates Smart mode (Gemini BYOK) with browser localStorage caching and
/// silent fallback to deterministic non-AI host recap/digest generation.
/// </summary>
public sealed partial class HostDigestService(
    ISmartSettingsService smart,
    IGeminiClient gemini,
    IDomInterop dom,
    IToastService toasts) : IHostDigestService
{
    private const string CacheStorageKey = "raconteur.smart.cache.v1";
    private const int MaxStoredEntries = 20;

    private static readonly string[] TheoryWords = ["theory", "think", "maybe", "probably", "sounds like", "guess", "bet", "wonder"];
    private static readonly string[] CorrectionWords = ["actually", "correction", "fyi", "clarify", "note that", "careful", "fake", "misleading"];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ConcurrentDictionary<string, HostDigest> _memory = new();
    private readonly ConcurrentDictionary<string, byte> _inFlight = new();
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
                            && !string.IsNullOrWhiteSpace(e.Recap)
                            && !string.IsNullOrWhiteSpace(e.Digest))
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

        if (!_inFlight.TryAdd(cacheKey, 0)) return;

        _ = RunAsync();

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
        Recap = BuildRecapText(episode),
        Digest = BuildDigestText(comments),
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

    internal static string BuildRecapText(Episode ep)
    {
        var author = string.IsNullOrWhiteSpace(ep.Author) ? "the author" : NarrationText.Spoken(ep.Author);
        var sentences = ExtractSentences(ep.Paragraphs);
        if (sentences.Count == 0)
            return $"{ep.Title} by {author} just wrapped up.";

        var sb = new StringBuilder();
        sb.Append(ep.Title.Trim());
        if (!EndsSentence(ep.Title)) sb.Append('.');
        sb.Append($" Told by {author}, the story opens as ");
        sb.Append(LowerFirst(sentences[0]));

        if (sentences.Count >= 3)
        {
            var mid = sentences[sentences.Count / 2];
            if (!string.Equals(mid, sentences[0], StringComparison.Ordinal))
            {
                sb.Append(' ');
                sb.Append(mid);
            }
        }

        if (sentences.Count >= 2)
        {
            var last = sentences[^1];
            if (!string.Equals(last, sentences[0], StringComparison.Ordinal))
            {
                sb.Append(" By the end, ");
                sb.Append(LowerFirst(last));
            }
        }

        return TruncateClean(sb.ToString(), 560);
    }

    internal static string BuildDigestText(IReadOnlyList<Comment> comments)
    {
        if (comments.Count == 0)
            return "No listener comments have been posted yet for this episode.";

        var topLevel = comments.Where(c => c.Depth == 0).OrderByDescending(c => c.Score).ToList();
        var opUpdates = comments.Where(c => c.IsUpdate || c.IsOP).OrderByDescending(c => c.IsUpdate).ThenByDescending(c => c.Score).ToList();
        var theories = topLevel.Where(c => ContainsAny(c.Text, TheoryWords)).ToList();
        var corrections = topLevel.Where(c => ContainsAny(c.Text, CorrectionWords)).ToList();

        var parts = new List<string>();
        parts.Add($"{comments.Count} {(comments.Count == 1 ? "comment" : "comments")} across {topLevel.Count} top-level threads.");

        if (opUpdates.Count > 0)
        {
            var op = opUpdates[0];
            var tag = op.IsUpdate ? "OP shared an update" : "OP chimed in";
            parts.Add($"{tag}: {SummarizeSnippet(op.Text, 150)}");
        }

        var top = topLevel.FirstOrDefault(c => opUpdates.Count == 0 || c.Id != opUpdates[0].Id);
        if (top is not null)
        {
            parts.Add($"Top listener reaction from {NarrationText.Spoken(top.Author)}: {SummarizeSnippet(top.Text, 150)}");
        }

        if (theories.Count > 0 && theories[0].Id != top?.Id)
        {
            parts.Add($"Listener theory from {NarrationText.Spoken(theories[0].Author)}: {SummarizeSnippet(theories[0].Text, 130)}");
        }
        else if (corrections.Count > 0 && corrections[0].Id != top?.Id)
        {
            parts.Add($"Note from {NarrationText.Spoken(corrections[0].Author)}: {SummarizeSnippet(corrections[0].Text, 130)}");
        }

        return string.Join(" ", parts);
    }

    internal static IReadOnlyList<CommentPick> BuildHeuristicPicks(IReadOnlyList<Comment> comments)
    {
        var replyCounts = comments
            .Where(c => !string.IsNullOrEmpty(c.ParentId))
            .GroupBy(c => c.ParentId!)
            .ToDictionary(g => g.Key, g => g.Count());

        return comments
            .Where(c => c.Depth == 0)
            .OrderByDescending(c => c.IsUpdate ? 1 : 0)
            .ThenByDescending(c => c.IsOP ? 1 : 0)
            .ThenByDescending(c => c.Score + replyCounts.GetValueOrDefault(c.Id) * 5)
            .Take(10)
            .Select(c =>
            {
                var reason = c.IsUpdate ? "OP update"
                    : c.IsOP ? "OP reply"
                    : replyCounts.GetValueOrDefault(c.Id) >= 2 ? "Active thread"
                    : "Top reaction";
                return new CommentPick(c.Id, reason);
            })
            .ToList();
    }

    private static List<string> ExtractSentences(IReadOnlyList<string> paragraphs)
    {
        var result = new List<string>();
        foreach (var raw in paragraphs)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var parts = SentenceSplitRegex().Split(raw.Trim());
            foreach (var p in parts)
            {
                var s = CollapseSpace(p);
                if (s.Length >= 20) result.Add(EndsSentence(s) ? s : s + ".");
                if (result.Count >= 16) return result;
            }
        }
        return result;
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
    private static string LowerFirst(string s) => s.Length > 1 && char.IsUpper(s[0]) && !char.IsUpper(s[1])
        ? char.ToLowerInvariant(s[0]) + s[1..]
        : s;

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplitRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    private sealed class CachedDigestEntry
    {
        public string EpisodeId { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Recap { get; set; } = string.Empty;
        public string Digest { get; set; } = string.Empty;
        public List<CachedPick> Picks { get; set; } = new();
        public DateTimeOffset GeneratedAt { get; set; }

        public HostDigest ToModel() => new()
        {
            EpisodeId = EpisodeId,
            Model = Model,
            Recap = Recap,
            Digest = Digest,
            Picks = Picks.Select(p => new CommentPick(p.CommentId, p.Reason)).ToList(),
            IsAiGenerated = true,
            GeneratedAt = GeneratedAt
        };

        public static CachedDigestEntry FromModel(HostDigest d) => new()
        {
            EpisodeId = d.EpisodeId,
            Model = d.Model ?? SmartSettingsService.DefaultModel,
            Recap = d.Recap,
            Digest = d.Digest,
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
