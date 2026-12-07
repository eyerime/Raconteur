namespace Raconteur.Services;

/// <summary>Per-user episode state (saved, listened). Becomes the episode_states table in segment 3.</summary>
public interface IEpisodeStateService
{
    Task SetSavedAsync(string episodeId, bool saved);
}
