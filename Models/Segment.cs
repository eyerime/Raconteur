namespace Raconteur.Models;

public enum SegmentKind { Story, Comment }

/// <summary>One narrated unit in the play queue: the story, or a single comment.</summary>
public class Segment
{
    public required string Id { get; init; }
    public required SegmentKind Kind { get; init; }
    public required string EpisodeId { get; init; }
    public string? Title { get; init; }       // story segments
    public string? CommentId { get; init; }   // comment segments
    public string? Author { get; init; }
    public string? Text { get; init; }
    public int Seconds { get; init; }
}
