using Raconteur.Models;

namespace Raconteur.Services;

public interface IFeedService
{
    /// <exception cref="FeedException">When the feed cannot be loaded.</exception>
    Task<IReadOnlyList<Episode>> GetEpisodesAsync(string channelId);
    Task<Episode> GetStoryAsync(string episodeId);
    Task<Episode> GetStoryAsync(Episode episode);
    /// <exception cref="FeedException">When the URL is not a readable feed.</exception>
    Task<FeedPreview> PreviewAsync(string url);
}
