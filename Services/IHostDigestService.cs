using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Produces post-story host recaps, comment digests, and curated comment picks.
/// When Smart mode (BYOK Gemini) is off, Raconteur behaves as before.
/// </summary>
public interface IHostDigestService
{
    event Action? Changed;

    bool IsHostActive { get; }
    Task EnsureCacheLoadedAsync();
    HostDigest? GetDigest(string episodeId);
    HostDigest BuildFallback(Episode episode, IReadOnlyList<Comment> comments);
    void PrepareInBackground(Episode episode, IReadOnlyList<Comment> comments);
    void ClearCache(string? episodeId = null);
}
