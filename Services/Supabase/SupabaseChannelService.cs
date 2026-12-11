using System.Text.Json;
using Raconteur.Models;

namespace Raconteur.Services.Supabase;

public sealed class SupabaseChannelService(SupabaseClient client, IDomInterop dom) : IChannelService
{
    private const string HiddenDefaultsStorageKey = "raconteur.hidden_channels.v1";

    private static readonly Channel[] DefaultChannels =
    [
        new("nosleep", "r/nosleep", true),
        new("tifu", "r/TIFU", true),
        new("aita", "r/AmItheAsshole", true),
    ];

    private HashSet<string>? _hiddenDefaults;

    public async Task<IReadOnlyList<Channel>> GetChannelsAsync()
    {
        var hidden = await GetHiddenDefaultsAsync();
        var list = DefaultChannels.Where(c => !hidden.Contains(c.Id)).ToList();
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
        if (DefaultChannels.Any(c => c.Id == channelId))
        {
            var hidden = await GetHiddenDefaultsAsync();
            if (hidden.Add(channelId))
                await SaveHiddenDefaultsAsync(hidden);
            return;
        }

        var escaped = Uri.EscapeDataString(channelId);
        await client.RestDeleteAsync($"channels?id=eq.{escaped}");
    }

    public async Task RestoreDefaultsAsync()
    {
        _hiddenDefaults = new HashSet<string>(StringComparer.Ordinal);
        await dom.RemoveStorageAsync(HiddenDefaultsStorageKey);
    }

    private async Task<HashSet<string>> GetHiddenDefaultsAsync()
    {
        if (_hiddenDefaults is not null) return _hiddenDefaults;
        var raw = await dom.GetStorageAsync(HiddenDefaultsStorageKey);
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var ids = JsonSerializer.Deserialize<List<string>>(raw);
                if (ids is not null)
                {
                    foreach (var id in ids)
                    {
                        if (!string.IsNullOrWhiteSpace(id)) set.Add(id);
                    }
                }
            }
            catch
            {
                // Ignore corrupt localStorage entry.
            }
        }
        _hiddenDefaults = set;
        return set;
    }

    private Task SaveHiddenDefaultsAsync(HashSet<string> hidden) =>
        dom.SetStorageAsync(HiddenDefaultsStorageKey, JsonSerializer.Serialize(hidden.ToArray()));

    private sealed class ChannelRow
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
    }
}
