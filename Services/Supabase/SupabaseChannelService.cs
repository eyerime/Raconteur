using Raconteur.Models;

namespace Raconteur.Services.Supabase;

public sealed class SupabaseChannelService(SupabaseClient client) : IChannelService
{
    private static readonly Channel[] DefaultChannels =
    [
        new("nosleep", "r/nosleep", true),
        new("tifu", "r/TIFU", true),
        new("aita", "r/AmItheAsshole", true),
    ];

    public async Task<IReadOnlyList<Channel>> GetChannelsAsync()
    {
        var list = DefaultChannels.ToList();
        var rows = await client.RestGetAsync<List<ChannelRow>>("channels?select=id,name,url&order=created_at.asc");
        foreach (var row in rows)
        {
            list.Add(new Channel(row.Id, row.Name, false, row.Url));
        }
        return list;
    }

    public async Task<Channel> AddAsync(FeedPreview preview)
    {
        await client.EnsureSessionAsync();
        var id = $"custom-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        await client.RestPostAsync("channels", new
        {
            id,
            user_id = client.UserId,
            name = preview.Name,
            url = preview.Url
        });
        return new Channel(id, preview.Name, false, preview.Url);
    }

    public async Task RemoveAsync(string channelId)
    {
        var escaped = Uri.EscapeDataString(channelId);
        await client.RestDeleteAsync($"channels?id=eq.{escaped}");
    }

    private sealed class ChannelRow
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
    }
}
