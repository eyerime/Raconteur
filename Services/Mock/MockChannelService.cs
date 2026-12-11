using Raconteur.Models;

namespace Raconteur.Services.Mock;

public sealed class MockChannelService(MockStore store) : IChannelService
{
    private static readonly Channel[] DefaultChannels =
    [
        new("nosleep", "r/nosleep", true),
        new("tifu", "r/TIFU", true),
        new("aita", "r/AmItheAsshole", true),
    ];

    public Task<IReadOnlyList<Channel>> GetChannelsAsync() =>
        Task.FromResult<IReadOnlyList<Channel>>(store.Channels.ToList());

    public Task<Channel> AddAsync(FeedPreview preview)
    {
        var id = $"custom-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        var channel = new Channel(id, preview.Name, false, preview.Url);
        store.Channels.Add(channel);

        var items = preview.Items.Append(new FeedPreviewItem("Notes from the archive", "u/editor", 7)).ToList();
        for (var n = 0; n < items.Count; n++)
        {
            var it = items[n];
            store.Episodes.Add(new Episode
            {
                Id = $"{id}-{n}", ChannelId = id, Title = it.Title, Author = it.Author,
                Published = $"{n + 1}d ago", Minutes = it.Minutes, Link = preview.Name,
                Paragraphs = new()
                {
                    $"This is a placeholder article imported from {preview.Name}. In the finished app, the full text of each entry in the feed would appear here, ready to read or follow along while it is narrated.",
                    "Long-form posts are split into paragraphs so the narration can keep its place and the reader stays comfortable at any font size."
                }
            });
        }
        return Task.FromResult(channel);
    }

    public Task RemoveAsync(string channelId)
    {
        store.Channels.RemoveAll(c => c.Id == channelId);
        store.Episodes.RemoveAll(e => e.ChannelId == channelId);
        return Task.CompletedTask;
    }

    public Task RestoreDefaultsAsync()
    {
        for (var i = DefaultChannels.Length - 1; i >= 0; i--)
        {
            var def = DefaultChannels[i];
            if (store.Channels.All(c => c.Id != def.Id))
                store.Channels.Insert(0, def);
        }
        return Task.CompletedTask;
    }
}
