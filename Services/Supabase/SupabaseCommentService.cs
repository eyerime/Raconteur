using System.Collections.Concurrent;
using Raconteur.Models;

namespace Raconteur.Services.Supabase;

public sealed class SupabaseCommentService(SupabaseClient client, SupabaseFeedService feeds) : ICommentService
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<Comment>> _cache = new();

    public async Task<IReadOnlyList<Comment>> GetCommentsAsync(string episodeId)
    {
        if (_cache.TryGetValue(episodeId, out var cached))
            return cached;

        try
        {
            var response = await client.InvokeFunctionAsync<CommentsRequest, CommentsResponse>(
                "feed-proxy",
                new CommentsRequest("comments", episodeId, feeds.GetCachedLink(episodeId)));

            var list = response.Comments.Select(c => new Comment
            {
                Id = c.Id,
                EpisodeId = episodeId,
                ParentId = c.ParentId,
                Author = c.Author,
                IsOP = c.IsOP,
                Score = c.Score,
                Mins = c.Mins,
                Text = c.Text,
                Depth = c.Depth,
                IsUpdate = c.IsUpdate
            }).ToList();

            _cache[episodeId] = list;
            return list;
        }
        catch (SupabaseFunctionException ex)
        {
            throw new CommentException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            throw new CommentException("Comments failed to load. The story is still available.", ex);
        }
    }

    public async Task<IReadOnlyList<Comment>> GetTopLevelAsync(string episodeId)
    {
        var all = await GetCommentsAsync(episodeId);
        return all.Where(c => c.Depth == 0).OrderByDescending(c => c.Score).ToList();
    }

    private sealed record CommentsRequest(string Action, string EpisodeId, string? Link);

    private sealed class CommentsResponse
    {
        public List<CommentDto> Comments { get; set; } = new();
    }

    private sealed class CommentDto
    {
        public string Id { get; set; } = string.Empty;
        public string? ParentId { get; set; }
        public string Author { get; set; } = string.Empty;
        public bool IsOP { get; set; }
        public int Score { get; set; }
        public int Mins { get; set; }
        public string Text { get; set; } = string.Empty;
        public int Depth { get; set; }
        public bool IsUpdate { get; set; }
    }
}
