using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>Per-user episode state (saved with snapshot, listened).</summary>
public interface IEpisodeStateService
{
    Task SetSavedAsync(Episode episode, bool saved);
    Task SetListenedAsync(string episodeId);
    Task<IReadOnlyList<Episode>> GetSavedAsync();
}
