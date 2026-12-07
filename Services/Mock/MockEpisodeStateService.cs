namespace Raconteur.Services.Mock;

public sealed class MockEpisodeStateService(MockStore store) : IEpisodeStateService
{
    public Task SetSavedAsync(string episodeId, bool saved)
    {
        var ep = store.Episodes.FirstOrDefault(e => e.Id == episodeId);
        if (ep is not null) ep.IsSaved = saved;
        return Task.CompletedTask;
    }

    public Task SetListenedAsync(string episodeId)
    {
        var ep = store.Episodes.FirstOrDefault(e => e.Id == episodeId);
        if (ep is not null) ep.IsListened = true;
        return Task.CompletedTask;
    }
}
