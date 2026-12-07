using Raconteur.Models;

namespace Raconteur.Services.Mock;

public sealed class MockCommentService(MockStore store) : ICommentService
{
    public async Task<IReadOnlyList<Comment>> GetCommentsAsync(string episodeId)
    {
        await Task.Delay(1400);

        // Demo failure: episode e2's comments fail the first time, Retry succeeds.
        if (episodeId == "e2" && store.FailedOnce.Add("comments:e2"))
            throw new CommentException("Comments failed to load. The story is still available.");

        return store.CommentsFor(episodeId);
    }

    public Task<IReadOnlyList<Comment>> GetTopLevelAsync(string episodeId) =>
        Task.FromResult<IReadOnlyList<Comment>>(
            store.CommentsFor(episodeId).Where(c => c.Depth == 0).OrderByDescending(c => c.Score).ToList());
}
