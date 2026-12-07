namespace Raconteur.Services.Supabase;

public sealed class SupabaseEpisodeStateService(SupabaseClient client) : IEpisodeStateService
{
    public Task SetSavedAsync(string episodeId, bool saved) =>
        client.RpcAsync("set_episode_saved", new { p_episode_id = episodeId, p_saved = saved });

    public Task SetListenedAsync(string episodeId) =>
        client.RpcAsync("set_episode_listened", new { p_episode_id = episodeId });
}
