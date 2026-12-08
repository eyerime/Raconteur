using Raconteur.Models;

namespace Raconteur.Services.Mock;

public sealed class MockEpisodeStateService(MockStore store) : IEpisodeStateService
{
    public Task SetSavedAsync(Episode episode, bool saved)
    {
        episode.IsSaved = saved;
        var ep = store.Episodes.FirstOrDefault(e => e.Id == episode.Id);
        if (ep is not null) ep.IsSaved = saved;
        return Task.CompletedTask;
    }

    public Task SetListenedAsync(string episodeId)
    {
        var ep = store.Episodes.FirstOrDefault(e => e.Id == episodeId);
        if (ep is not null) ep.IsListened = true;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Episode>> GetSavedAsync() =>
        Task.FromResult<IReadOnlyList<Episode>>(store.Episodes.Where(e => e.IsSaved).ToList());
}
