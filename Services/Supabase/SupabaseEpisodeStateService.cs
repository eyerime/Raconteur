using Raconteur.Models;

namespace Raconteur.Services.Supabase;

public sealed class SupabaseEpisodeStateService(SupabaseClient client) : IEpisodeStateService
{
    public Task SetSavedAsync(Episode episode, bool saved) =>
        client.RpcAsync("set_episode_saved", new
        {
            p_episode_id = episode.Id,
            p_saved = saved,
            p_channel_id = episode.ChannelId,
            p_title = episode.Title,
            p_author = episode.Author,
            p_link = episode.Link,
            p_minutes = episode.Minutes
        });

    public Task SetListenedAsync(string episodeId) =>
        client.RpcAsync("set_episode_listened", new { p_episode_id = episodeId });

    public async Task<IReadOnlyList<Episode>> GetSavedAsync()
    {
        var rows = await client.RestGetAsync<List<SavedEpisodeRow>>(
            "episode_states?is_saved=eq.true&select=episode_id,channel_id,title,author,link,minutes,is_listened,updated_at&order=updated_at.desc");

        return rows.Select(r => new Episode
        {
            Id = r.EpisodeId,
            ChannelId = !string.IsNullOrWhiteSpace(r.ChannelId) ? r.ChannelId : InferChannelId(r.EpisodeId),
            Title = !string.IsNullOrWhiteSpace(r.Title) ? r.Title : "Saved story",
            Author = !string.IsNullOrWhiteSpace(r.Author) ? r.Author : "Unknown author",
            Published = FormatRelative(r.UpdatedAt),
            Minutes = r.Minutes is > 0 ? r.Minutes.Value : 1,
            IsSaved = true,
            IsListened = r.IsListened,
            Link = r.Link ?? string.Empty
        }).ToList();
    }

    private static string InferChannelId(string episodeId)
    {
        if (!episodeId.StartsWith("reddit:", StringComparison.Ordinal)) return string.Empty;
        var parts = episodeId.Split(':', 3);
        return parts.Length >= 2 ? parts[1].ToLowerInvariant() switch
        {
            "nosleep" => "nosleep",
            "tifu" => "tifu",
            "amitheasshole" => "aita",
            _ => string.Empty
        } : string.Empty;
    }

    private static string FormatRelative(DateTimeOffset updatedAt)
    {
        if (updatedAt == default) return "Saved";
        var diff = DateTimeOffset.UtcNow - updatedAt;
        if (diff.TotalMinutes < 1) return "just now";
        if (diff.TotalHours < 1) return $"{Math.Max(1, (int)diff.TotalMinutes)}m ago";
        if (diff.TotalDays < 1) return $"{(int)diff.TotalHours}h ago";
        return $"{(int)diff.TotalDays}d ago";
    }

    private sealed class SavedEpisodeRow
    {
        public string EpisodeId { get; set; } = string.Empty;
        public string? ChannelId { get; set; }
        public string? Title { get; set; }
        public string? Author { get; set; }
        public string? Link { get; set; }
        public int? Minutes { get; set; }
        public bool IsListened { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }
}
