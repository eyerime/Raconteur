using Raconteur.Helpers;
using Raconteur.Models;

namespace Raconteur.Services.Mock;

public sealed class MockFeedService(MockStore store) : IFeedService
{
    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(string channelId)
    {
        await Task.Delay(700); // simulated network wait so skeletons are visible

        // Demo failure: r/AmItheAsshole fails the first time, Retry succeeds.
        if (channelId == "aita" && store.FailedOnce.Add("feed:aita"))
            throw new FeedException("This feed failed to load.");

        return store.Episodes.Where(e => e.ChannelId == channelId && !store.HiddenEpisodeIds.Contains(e.Id)).ToList();
    }

    public async Task<Episode> GetStoryAsync(string episodeId)
    {
        await Task.Delay(600);
        return store.Episodes.FirstOrDefault(e => e.Id == episodeId)
            ?? throw new FeedException("This story could not be found.");
    }

    public Task<Episode> GetStoryAsync(Episode episode) => GetStoryAsync(episode.Id);

    public async Task<FeedPreview> PreviewAsync(string url)
    {
        await Task.Delay(800);

        // Demo failure: any URL containing "fail" shows the error with Retry.
        if (url.Contains("fail", StringComparison.OrdinalIgnoreCase))
            throw new FeedException("Couldn't load this feed. Check the URL and try again.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new FeedException("That doesn't look like a valid URL. Start with https://");

        var host = FeedUrlValidator.HostOf(uri);
        var name = host.Split('.')[0];
        return new FeedPreview(host, url, new List<FeedPreviewItem>
        {
            new($"Latest from {host}", $"u/{name}", 6),
            new("The weekly roundup, in full", $"u/{name}", 9),
            new("An interview worth the long read", "u/editor", 12),
            new("Release notes and what comes next", "u/staff", 5),
        });
    }
}
