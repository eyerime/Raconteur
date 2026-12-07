namespace Raconteur.Models;

public record FeedPreviewItem(string Title, string Author, int Minutes);

/// <summary>What the import dialog shows before the user confirms.</summary>
public record FeedPreview(string Name, string Url, IReadOnlyList<FeedPreviewItem> Items);
