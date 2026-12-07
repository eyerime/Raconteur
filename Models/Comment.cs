namespace Raconteur.Models;

public class Comment
{
    public required string Id { get; init; }
    public required string EpisodeId { get; init; }
    public string? ParentId { get; init; }
    public required string Author { get; init; }
    public bool IsOP { get; init; }
    public int Score { get; init; }
    /// <summary>Age of the comment in minutes (smaller = newer).</summary>
    public int Mins { get; init; }
    public required string Text { get; init; }
    public int Depth { get; init; }
    public bool IsUpdate { get; init; }
}
