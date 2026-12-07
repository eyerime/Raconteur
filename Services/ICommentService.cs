using Raconteur.Models;

namespace Raconteur.Services;

public interface ICommentService
{
    /// <exception cref="CommentException">When comments cannot be loaded.</exception>
    Task<IReadOnlyList<Comment>> GetCommentsAsync(string episodeId);
    /// <summary>Top-level comments, highest score first. Used to build the narration queue.</summary>
    Task<IReadOnlyList<Comment>> GetTopLevelAsync(string episodeId);
}
