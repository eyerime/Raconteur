namespace Raconteur.Models;

public enum SegmentKind { Story, CommentsDigest, Comment }

/// <summary>One narrated unit in the play queue: story, host comments &amp; OP update, or a single comment.</summary>
public class Segment
{
    public required string Id { get; init; }
    public required SegmentKind Kind { get; init; }
    public required string EpisodeId { get; init; }
    public string? Title { get; init; }       // story and host segments
    public string? CommentId { get; init; }   // comment segments
    public string? Author { get; init; }
    public string? Text { get; init; }       // preview text shown in the queue
    /// <summary>What the speech engine reads for this segment.</summary>
    public required string Narration { get; init; }
    /// <summary>Estimated duration at 1x speed.</summary>
    public int Seconds { get; init; }
}
