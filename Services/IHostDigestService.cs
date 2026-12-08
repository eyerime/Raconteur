using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Produces post-story comment syntheses, OP state updates, and curated storytelling comment picks.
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
    Task WaitIfInFlightAsync(string episodeId, TimeSpan maxWait);
    void ClearCache(string? episodeId = null);
}
