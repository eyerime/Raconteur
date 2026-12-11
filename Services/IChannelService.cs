using Raconteur.Models;

namespace Raconteur.Services;

public interface IChannelService
{
    Task<IReadOnlyList<Channel>> GetChannelsAsync();
    /// <summary>Creates a channel (and its episodes) from a confirmed import preview.</summary>
    Task<Channel> AddAsync(FeedPreview preview);
    Task RemoveAsync(string channelId);
    Task RestoreDefaultsAsync();
}
