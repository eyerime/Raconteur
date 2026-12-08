namespace Raconteur.Models;

public sealed record CommentPick(string CommentId, string Reason);

/// <summary>Post-story host recap, comments digest, and curated comment picks for an episode.</summary>
public sealed class HostDigest
{
    public required string EpisodeId { get; init; }
    public required string Recap { get; init; }
    public required string Digest { get; init; }
    public IReadOnlyList<CommentPick> Picks { get; init; } = Array.Empty<CommentPick>();
    public bool IsAiGenerated { get; init; }
    public string? Model { get; init; }
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.UtcNow;
}
