using System.Collections.Concurrent;
using Raconteur.Models;

namespace Raconteur.Services.Supabase;

public sealed class SupabaseFeedService(SupabaseClient client, IChannelService channels) : IFeedService
{
    private readonly ConcurrentDictionary<string, Episode> _episodeCache = new();

    internal string? GetCachedLink(string episodeId) =>
        _episodeCache.TryGetValue(episodeId, out var ep) ? ep.Link : null;

    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(string channelId)
    {
        try
        {
            string? channelUrl = null;
            if (channelId is not ("nosleep" or "tifu" or "aita"))
            {
                var all = await channels.GetChannelsAsync();
                channelUrl = all.FirstOrDefault(c => c.Id == channelId)?.Url;
                if (string.IsNullOrWhiteSpace(channelUrl))
                    throw new FeedException("This channel could not be found.");
            }

            var response = await client.InvokeFunctionAsync<EpisodesRequest, EpisodesResponse>(
                "feed-proxy",
                new EpisodesRequest("episodes", channelId, channelUrl));

            var states = await LoadStatesSafeAsync();
            var list = new List<Episode>(response.Episodes.Count);
            foreach (var dto in response.Episodes)
            {
                states.TryGetValue(dto.Id, out var state);
                var ep = new Episode
                {
                    Id = dto.Id,
                    ChannelId = channelId,
                    Title = dto.Title,
                    Author = dto.Author,
                    Published = dto.Published,
                    Minutes = dto.Minutes,
                    IsSaved = state?.IsSaved ?? false,
                    IsListened = state?.IsListened ?? false,
                    Link = dto.Link,
                    Paragraphs = dto.Paragraphs
                };
                _episodeCache[ep.Id] = ep;
                list.Add(ep);
            }
            return list;
        }
        catch (FeedException)
        {
            throw;
        }
        catch (SupabaseFunctionException ex)
        {
            throw new FeedException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            throw new FeedException("This feed failed to load.", ex);
        }
    }

    public async Task<Episode> GetStoryAsync(string episodeId)
    {
        if (_episodeCache.TryGetValue(episodeId, out var cached) && cached.Paragraphs.Count > 0)
            return cached;

        try
        {
            var response = await client.InvokeFunctionAsync<StoryRequest, StoryResponse>(
                "feed-proxy",
                new StoryRequest("story", episodeId, GetCachedLink(episodeId)));

            var dto = response.Episode ?? throw new FeedException("This story could not be found.");
            var ep = new Episode
            {
                Id = dto.Id,
                ChannelId = dto.ChannelId,
                Title = dto.Title,
                Author = dto.Author,
                Published = dto.Published,
                Minutes = dto.Minutes,
                Link = dto.Link,
                Paragraphs = dto.Paragraphs
            };
            _episodeCache[ep.Id] = ep;
            return ep;
        }
        catch (FeedException)
        {
            throw;
        }
        catch (SupabaseFunctionException ex)
        {
            throw new FeedException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            throw new FeedException("Couldn't load this story. Try again.", ex);
        }
    }

    public async Task<FeedPreview> PreviewAsync(string url)
    {
        try
        {
            var response = await client.InvokeFunctionAsync<PreviewRequest, PreviewResponse>(
                "feed-proxy",
                new PreviewRequest("preview", url.Trim()));

            var items = response.Items
                .Select(i => new FeedPreviewItem(i.Title, i.Author, i.Minutes))
                .ToList();
            return new FeedPreview(response.Name, response.Url, items);
        }
        catch (SupabaseFunctionException ex)
        {
            throw new FeedException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            throw new FeedException("Couldn't load this feed. Check the URL and try again.", ex);
        }
    }

    private async Task<Dictionary<string, EpisodeStateRow>> LoadStatesSafeAsync()
    {
        try
        {
            var rows = await client.RestGetAsync<List<EpisodeStateRow>>(
                "episode_states?select=episode_id,is_saved,is_listened");
            return rows.ToDictionary(r => r.EpisodeId, StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, EpisodeStateRow>();
        }
    }

    private sealed record EpisodesRequest(string Action, string ChannelId, string? ChannelUrl);
    private sealed record StoryRequest(string Action, string EpisodeId, string? Link);
    private sealed record PreviewRequest(string Action, string Url);

    private sealed class EpisodesResponse
    {
        public List<EpisodeDto> Episodes { get; set; } = new();
    }

    private sealed class StoryResponse
    {
        public EpisodeDto? Episode { get; set; }
    }

    private sealed class PreviewResponse
    {
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public List<PreviewItemDto> Items { get; set; } = new();
    }

    private sealed class PreviewItemDto
    {
        public string Title { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public int Minutes { get; set; }
    }

    private sealed class EpisodeDto
    {
        public string Id { get; set; } = string.Empty;
        public string ChannelId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Published { get; set; } = string.Empty;
        public int Minutes { get; set; }
        public string Link { get; set; } = string.Empty;
        public List<string> Paragraphs { get; set; } = new();
    }

    private sealed class EpisodeStateRow
    {
        public string EpisodeId { get; set; } = string.Empty;
        public bool IsSaved { get; set; }
        public bool IsListened { get; set; }
    }
}
