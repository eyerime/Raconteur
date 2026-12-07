using Raconteur.Models;

namespace Raconteur.Helpers;

/// <summary>Builds the text the speech engine reads, and estimates how long it takes.</summary>
public static class NarrationText
{
    private const double SecondsPerWord = 0.4; // about 150 words per minute at 1x

    public static string ForStory(Episode ep) =>
        EndSentence(ep.Title) + "\n" + string.Join("\n", ep.Paragraphs);

    public static string ForComment(Comment c) =>
        $"Comment from {Spoken(c.Author)}. {c.Text}";

    /// <summary>"u/harbor_lamp" is read as "harbor lamp".</summary>
    public static string Spoken(string author) =>
        (author.StartsWith("u/", StringComparison.OrdinalIgnoreCase) ? author[2..] : author).Replace('_', ' ');

    public static int EstimateSeconds(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Max(12, (int)Math.Round(words * SecondsPerWord));
    }

    private static string EndSentence(string s) =>
        s.Length > 0 && ".!?".Contains(s[^1]) ? s : s + ".";
}
