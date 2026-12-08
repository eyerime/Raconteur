using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Raconteur.Helpers;
using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Deterministic non-AI host digest builder and cache.
/// Serves as the zero-dependency fallback when Smart mode is unavailable or blocked.
/// </summary>
public sealed partial class HostDigestService : IHostDigestService
{
    private static readonly string[] TheoryWords = ["theory", "think", "maybe", "probably", "sounds like", "guess", "bet", "wonder"];
    private static readonly string[] CorrectionWords = ["actually", "correction", "fyi", "clarify", "note that", "careful", "fake", "misleading"];

    private readonly ConcurrentDictionary<string, HostDigest> _cache = new();

    public event Action? Changed;

    public bool IsHostActive => false;

    public HostDigest? GetDigest(string episodeId) =>
        _cache.TryGetValue(episodeId, out var digest) ? digest : null;

    public void PrepareInBackground(Episode episode, IReadOnlyList<Comment> comments)
    {
        // Deterministic mode needs no background network request; overridden/composed in Smart mode.
    }

    public void ClearCache(string? episodeId = null)
    {
        if (episodeId is null) _cache.Clear();
        else _cache.TryRemove(episodeId, out _);
        Changed?.Invoke();
    }

    public HostDigest BuildFallback(Episode episode, IReadOnlyList<Comment> comments)
    {
        if (_cache.TryGetValue(episode.Id, out var existing) && !existing.IsAiGenerated)
            return existing;

        var recap = BuildRecapText(episode);
        var digest = BuildDigestText(comments);
        var picks = BuildHeuristicPicks(comments);

        var result = new HostDigest
        {
            EpisodeId = episode.Id,
            Recap = recap,
            Digest = digest,
            Picks = picks,
            IsAiGenerated = false,
            Model = null,
            GeneratedAt = DateTimeOffset.UtcNow
        };
        _cache[episode.Id] = result;
        return result;
    }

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
}
