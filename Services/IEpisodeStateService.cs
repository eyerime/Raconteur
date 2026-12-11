using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>Per-user episode state (saved with snapshot, listened, hidden/deleted).</summary>
public interface IEpisodeStateService
{
    Task SetSavedAsync(Episode episode, bool saved);
    Task SetListenedAsync(string episodeId);
    Task<IReadOnlyList<Episode>> GetSavedAsync();
    Task DeleteAsync(Episode episode);
    Task<IReadOnlySet<string>> GetHiddenIdsAsync();
}
