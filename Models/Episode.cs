namespace Raconteur.Models;

/// <summary>One post of a feed. Plays like a podcast episode.</summary>
public class Episode
{
    public required string Id { get; init; }
    public required string ChannelId { get; init; }
    public required string Title { get; init; }
    public required string Author { get; init; }
    public required string Published { get; init; }
    public int Minutes { get; init; }
    public bool IsListened { get; set; }
    public bool IsSaved { get; set; }
    public required string Link { get; init; }
    public List<string> Paragraphs { get; init; } = new();
}
