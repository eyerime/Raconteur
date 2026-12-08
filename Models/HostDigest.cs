namespace Raconteur.Models;

public sealed record CommentPick(string CommentId, string Reason);

/// <summary>Post-story host comment synthesis, OP current state, and curated storytelling comment picks.</summary>
public sealed class HostDigest
{
    public required string EpisodeId { get; init; }
    public required string CommentsSummary { get; init; }
    public required string OpStatus { get; init; }
    public IReadOnlyList<CommentPick> Picks { get; init; } = Array.Empty<CommentPick>();
    public bool IsAiGenerated { get; init; }
    public string? Model { get; init; }
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.UtcNow;
}
