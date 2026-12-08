using System.Text;
using Raconteur.Models;

namespace Raconteur.Helpers;

public readonly record struct TextSpan(int Start, int Length);

public sealed record StoryNarration(string Text, int TitleLength, IReadOnlyList<TextSpan> ParagraphSpans);

public sealed record CommentNarration(string Text, int TextStart);

public sealed record DigestNarration(string Text, int CommentsStart, int CommentsLength, int OpStatusStart, int OpStatusLength);

/// <summary>Builds the text the speech engine reads, maps offsets back to UI text, and estimates duration.</summary>
public static class NarrationText
{
    private const double SecondsPerWord = 0.4; // about 150 words per minute at 1x

    public static StoryNarration BuildStory(Episode ep)
    {
        var sb = new StringBuilder();
        var title = ep.Title ?? string.Empty;
        sb.Append(title);
        if (title.Length > 0 && !".!?".Contains(title[^1])) sb.Append('.');

        var spans = new List<TextSpan>(ep.Paragraphs.Count);
        foreach (var raw in ep.Paragraphs)
        {
            sb.Append('\n');
            var p = raw ?? string.Empty;
            var start = sb.Length;
            sb.Append(p);
            spans.Add(new TextSpan(start, p.Length));
        }

        return new StoryNarration(sb.ToString(), title.Length, spans);
    }

    public static CommentNarration BuildComment(Comment c)
    {
        var prefix = $"Comment from {Spoken(c.Author)}. ";
        return new CommentNarration(prefix + c.Text, prefix.Length);
    }

    public static DigestNarration BuildDigest(string commentsSummary, string opStatus)
    {
        var sb = new StringBuilder();
        sb.Append("What the comments suggested. ");
        var commentsStart = sb.Length;
        sb.Append(commentsSummary);
        var commentsLength = commentsSummary.Length;

        sb.Append("\n\nCurrent state of the OP. ");
        var opStart = sb.Length;
        sb.Append(opStatus);
        var opLength = opStatus.Length;

        return new DigestNarration(sb.ToString(), commentsStart, commentsLength, opStart, opLength);
    }

    public static string ForStory(Episode ep) => BuildStory(ep).Text;

    public static string ForComment(Comment c) => BuildComment(c).Text;

    public static string ForDigest(HostDigest digest) =>
        BuildDigest(digest.CommentsSummary, digest.OpStatus).Text;

    /// <summary>Clips a segment-level range [rangeStart, rangeEnd) onto a local slice [spanStart, spanStart + spanLength).</summary>
    public static (int Start, int End)? Clip((int Start, int End)? range, int spanStart, int spanLength)
    {
        if (range is null || spanLength <= 0) return null;
        var spanEnd = spanStart + spanLength;
        var s = Math.Max(range.Value.Start, spanStart);
        var e = Math.Min(range.Value.End, spanEnd);
        return e > s ? (s - spanStart, e - spanStart) : null;
    }

    /// <summary>"u/harbor_lamp" is read as "harbor lamp".</summary>
    public static string Spoken(string author) =>
        (author.StartsWith("u/", StringComparison.OrdinalIgnoreCase) ? author[2..] : author).Replace('_', ' ');

    public static int EstimateSeconds(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Max(12, (int)Math.Round(words * SecondsPerWord));
    }
}
