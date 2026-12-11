using Microsoft.AspNetCore.Components;
using Raconteur.Models;
using Raconteur.Services;

namespace Raconteur.Pages;

/// <summary>
/// Main screen. Holds UI state and delegates all data work to injected services.
/// Routes: "/" and "/c/{ChannelId}" (so refreshing a channel URL works with SPA fallback hosting).
/// </summary>
public partial class Home : IDisposable
{
    private const string DefaultChannelId = "nosleep";

    private List<Channel> _channels = new();
    private IReadOnlyList<Episode> _episodes = Array.Empty<Episode>();
    private List<Episode> _savedEpisodes = new();
    private Episode? _selected;
    private string _channelId = DefaultChannelId;
    private string? _loadedChannelId;
    private bool _channelsLoaded;
    private EpisodeFilter _filter = EpisodeFilter.All;
    private LoadStatus _feedStatus = LoadStatus.Loading;
    private LoadStatus _savedStatus = LoadStatus.Ready;
    private bool _storyLoading;
    private bool _showReader; // mobile only: list vs reader
    private string? _importUrl;
    private bool _smartOpen;
    private Channel? _removing;
    private Episode? _deletingEpisode;

    [Inject] private IChannelService Channels { get; set; } = default!;
    [Inject] private IFeedService Feeds { get; set; } = default!;
    [Inject] private IEpisodeStateService EpisodeStates { get; set; } = default!;
    [Inject] private ISettingsService Settings { get; set; } = default!;
    [Inject] private ISmartSettingsService SmartSettings { get; set; } = default!;
    [Inject] private IHostDigestService HostDigest { get; set; } = default!;
    [Inject] private IPlayerService Player { get; set; } = default!;
    [Inject] private IToastService Toasts { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Parameter] public string? ChannelId { get; set; }

    private string? _activeChannelName => _channels.FirstOrDefault(c => c.Id == _channelId)?.Name;

    private HostDigest? ActiveDigest =>
        _selected is null ? null : HostDigest.GetDigest(_selected.Id);

    private string? ActiveCommentId =>
        _selected is not null && Player.Episode?.Id == _selected.Id && Player.CurrentSegment?.Kind == SegmentKind.Comment
            ? Player.CurrentSegment.CommentId
            : null;

    private (int Start, int End)? ActiveStoryRange =>
        _selected is not null && Player.Episode?.Id == _selected.Id && Player.Started && Player.CurrentSegment?.Kind == SegmentKind.Story
            ? Player.ActiveRange
            : null;

    private (int Start, int End)? ActiveDigestRange =>
        _selected is not null && Player.Episode?.Id == _selected.Id && Player.Started && Player.CurrentSegment?.Kind == SegmentKind.CommentsDigest
            ? Player.ActiveRange
            : null;

    private (int Start, int End)? ActiveCommentRange =>
        ActiveCommentId is not null && Player.Started
            ? Player.ActiveRange
            : null;

    private string NameOf(string? channelId) =>
        _channels.FirstOrDefault(c => c.Id == channelId)?.Name
        ?? (string.IsNullOrWhiteSpace(channelId) || channelId.StartsWith("custom-", StringComparison.Ordinal) ? "Saved" : channelId);

    protected override void OnInitialized()
    {
        Player.Changed += OnPlayerChanged;
        HostDigest.Changed += OnHostChanged;
        SmartSettings.Changed += OnSmartChanged;
    }

    private void OnHostChanged() => _ = InvokeAsync(StateHasChanged);

    private void OnSmartChanged()
    {
        _ = InvokeAsync(async () =>
        {
            await HostDigest.EnsureCacheLoadedAsync();
            await Player.RebuildQueueAsync();
            StateHasChanged();
        });
    }

    private void OnPlayerChanged()
    {
        if (Player.Episode is { IsListened: true } played)
        {
            foreach (var e in _episodes.Where(e => e.Id == played.Id)) e.IsListened = true;
            foreach (var e in _savedEpisodes.Where(e => e.Id == played.Id)) e.IsListened = true;
            if (_selected?.Id == played.Id) _selected.IsListened = true;
        }
        _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        Player.Changed -= OnPlayerChanged;
        HostDigest.Changed -= OnHostChanged;
        SmartSettings.Changed -= OnSmartChanged;
    }

    // ---- routing and loading ----

    protected override async Task OnParametersSetAsync()
    {
        if (!_channelsLoaded)
        {
            try
            {
                var channelsTask = Channels.GetChannelsAsync();
                var settingsTask = Settings.LoadAsync();
                var smartTask = SmartSettings.LoadAsync();
                await Task.WhenAll(channelsTask, settingsTask, smartTask);
                await HostDigest.EnsureCacheLoadedAsync();
                _channels = channelsTask.Result.ToList();
            }
            catch (Exception)
            {
                _channels =
                [
                    new("nosleep", "r/nosleep", true),
                    new("tifu", "r/TIFU", true),
                    new("aita", "r/AmItheAsshole", true),
                ];
                Toasts.Show("Couldn't sync channels. Check your connection.");
            }
            _channelsLoaded = true;
        }

        if (_channels.Count == 0)
        {
            _channelId = string.Empty;
            _loadedChannelId = null;
            _episodes = Array.Empty<Episode>();
            if (_filter != EpisodeFilter.Saved) _selected = null;
            _feedStatus = LoadStatus.Ready;
            if (ChannelId is not null)
                Nav.NavigateTo("/", replace: true);
            return;
        }

        var target = !string.IsNullOrEmpty(ChannelId) ? ChannelId : _channels[0].Id;
        if (_channels.All(c => c.Id != target))
        {
            Nav.NavigateTo("/", replace: true);
            return;
        }
        if (target == _loadedChannelId) return;

        _channelId = target;
        await LoadChannelAsync();
    }

    private async Task LoadChannelAsync()
    {
        var id = _channelId;
        _loadedChannelId = id;
        _feedStatus = LoadStatus.Loading;
        StateHasChanged();
        try
        {
            var episodes = await Feeds.GetEpisodesAsync(id);
            if (id != _channelId) return; // user moved on while loading

            _episodes = episodes;
            _feedStatus = LoadStatus.Ready;

            var changed = _selected is null || (_filter != EpisodeFilter.Saved && episodes.All(e => e.Id != _selected.Id));
            if (changed) _selected = episodes.FirstOrDefault();
            if (Player.Episode is null && _selected is not null) await Player.LoadAsync(_selected);
            if (changed) await LoadStoryAsync();
        }
        catch (Exception)
        {
            // FeedException or anything unexpected: the list shows a friendly error with Retry.
            if (id == _channelId)
            {
                _episodes = Array.Empty<Episode>();
                _feedStatus = LoadStatus.Error;
            }
        }
    }

    private async Task LoadSavedAsync()
    {
        _savedStatus = LoadStatus.Loading;
        StateHasChanged();
        try
        {
            var saved = await EpisodeStates.GetSavedAsync();
            _savedEpisodes = saved.ToList();
            _savedStatus = LoadStatus.Ready;
        }
        catch (Exception)
        {
            _savedStatus = LoadStatus.Error;
        }
    }

    private Task RetryCurrentListAsync() =>
        _filter == EpisodeFilter.Saved ? LoadSavedAsync() : LoadChannelAsync();

    private async Task OnFilterChanged(EpisodeFilter filter)
    {
        _filter = filter;
        if (filter == EpisodeFilter.Saved)
        {
            await LoadSavedAsync();
        }
    }

    private async Task LoadStoryAsync()
    {
        var episode = _selected;
        if (episode is null) { _storyLoading = false; return; }

        _storyLoading = true;
        StateHasChanged();
        try
        {
            var loaded = await Feeds.GetStoryAsync(episode);
            if (_selected?.Id == episode.Id)
            {
                _selected = loaded;
                ReplaceInLists(loaded);
                if ((Player.Episode?.Id == loaded.Id && Player.Episode.Paragraphs.Count == 0)
                    || (!Player.Started && !Player.IsPlaying && Player.Episode?.Id != loaded.Id))
                {
                    await Player.LoadAsync(loaded);
                }
            }
        }
        catch (Exception) { Toasts.Show("Couldn't load this story. Try again."); }
        if (_selected?.Id == episode.Id) _storyLoading = false;
    }

    private void ReplaceInLists(Episode loaded)
    {
        var savedIdx = _savedEpisodes.FindIndex(e => e.Id == loaded.Id);
        if (savedIdx >= 0) _savedEpisodes[savedIdx] = loaded;
    }

    // ---- navigation handlers ----

    private void SelectChannel(string id)
    {
        _filter = EpisodeFilter.All;
        Nav.NavigateTo($"/c/{Uri.EscapeDataString(id)}");
    }

    private async Task SelectEpisode(Episode episode)
    {
        _selected = episode;
        _showReader = true;
        await LoadStoryAsync();
    }

    private void BackToList() => _showReader = false;

    // ---- reader ----

    private async Task SetFontSize(int px)
    {
        Settings.Current.FontSize = Math.Clamp(px, 14, 28);
        try { await Settings.SaveAsync(); }
        catch (Exception) { Toasts.Show("Couldn't save font size."); }
    }

    private async Task ToggleSave()
    {
        var episode = _selected;
        if (episode is null) return;
        var saved = !episode.IsSaved;
        try
        {
            await EpisodeStates.SetSavedAsync(episode, saved);
            episode.IsSaved = saved;
            foreach (var e in _episodes.Where(e => e.Id == episode.Id)) e.IsSaved = saved;
            if (saved)
            {
                if (_savedEpisodes.All(e => e.Id != episode.Id)) _savedEpisodes.Insert(0, episode);
            }
            else
            {
                _savedEpisodes.RemoveAll(e => e.Id == episode.Id);
            }
        }
        catch (Exception)
        {
            Toasts.Show("Couldn't update this episode. Try again.");
        }
    }

    // ---- playback ----

    private async Task PlayEpisode(Episode episode)
    {
        if (Player.Episode?.Id == episode.Id)
        {
            Player.Toggle();
            return;
        }

        var target = episode;
        if (target.Paragraphs.Count == 0)
        {
            try
            {
                target = await Feeds.GetStoryAsync(episode);
                if (_selected?.Id == target.Id) _selected = target;
                ReplaceInLists(target);
            }
            catch (Exception)
            {
                Toasts.Show("Couldn't load this story. Try again.");
                return;
            }
        }

        await Player.PlayEpisodeAsync(target);
    }

    private async Task PlayFromComment(string commentId)
    {
        if (_selected is not null) await Player.PlayFromCommentAsync(_selected, commentId);
    }

    private async Task SetMode(NarrateMode mode)
    {
        Settings.Current.Mode = mode;
        try { await Settings.SaveAsync(); }
        catch (Exception) { Toasts.Show("Couldn't save narration preference."); }
        await Player.RebuildQueueAsync();
    }

    // ---- import ----

    private void OpenImport(string url) => _importUrl = url;
    private void CloseImport() => _importUrl = null;

    // ---- smart settings ----

    private void OpenSmart() => _smartOpen = true;
    private void CloseSmart() => _smartOpen = false;

    private async Task ConfirmImport(FeedPreview preview)
    {
        try
        {
            var channel = await Channels.AddAsync(preview);
            _channels.Add(channel);
            _importUrl = null;
            Toasts.Show($"Imported {channel.Name}");
            SelectChannel(channel.Id);
        }
        catch (Exception)
        {
            Toasts.Show("Couldn't import this feed. Try again.");
        }
    }

    // ---- delete / restore feed ----

    private void AskRemove(Channel channel) => _removing = channel;

    private void AskRemoveActive()
    {
        var active = _channels.FirstOrDefault(c => c.Id == _channelId);
        if (active is not null) _removing = active;
    }

    private void CancelRemove() => _removing = null;

    private async Task ConfirmRemove()
    {
        var channel = _removing;
        if (channel is null) return;
        _removing = null;
        try
        {
            var playingHere = Player.Episode?.ChannelId == channel.Id;
            await Channels.RemoveAsync(channel.Id);
            _channels.RemoveAll(c => c.Id == channel.Id);
            var nextChannel = _channels.FirstOrDefault();

            if (playingHere)
            {
                Player.Clear();
                if (_channelId != channel.Id && _selected is not null)
                    await Player.LoadAsync(_selected);
            }

            if (_channelId == channel.Id)
            {
                _showReader = false;
                _loadedChannelId = null;
                if (nextChannel is not null)
                {
                    SelectChannel(nextChannel.Id);
                }
                else
                {
                    _channelId = string.Empty;
                    _episodes = Array.Empty<Episode>();
                    if (_filter != EpisodeFilter.Saved) _selected = null;
                    _feedStatus = LoadStatus.Ready;
                    if (ChannelId is not null) Nav.NavigateTo("/", replace: true);
                }
            }

            Toasts.Show($"Deleted {channel.Name}");
        }
        catch (Exception)
        {
            Toasts.Show("Couldn't delete this feed. Try again.");
        }
    }

    private async Task RestoreDefaultsAsync()
    {
        try
        {
            await Channels.RestoreDefaultsAsync();
            _channels = (await Channels.GetChannelsAsync()).ToList();
            _loadedChannelId = null;
            if (_channels.Count > 0)
                SelectChannel(_channels[0].Id);
            Toasts.Show("Default feeds restored");
        }
        catch (Exception)
        {
            Toasts.Show("Couldn't restore default feeds.");
        }
    }

    // ---- delete post ----

    private void AskDeleteEpisode(Episode episode) => _deletingEpisode = episode;

    private void AskDeleteSelected()
    {
        if (_selected is not null) _deletingEpisode = _selected;
    }

    private void CancelDeleteEpisode() => _deletingEpisode = null;

    private List<Episode> VisibleListForFilter() => _filter switch
    {
        EpisodeFilter.Saved => _savedEpisodes.ToList(),
        EpisodeFilter.Unplayed => _episodes.Where(e => !e.IsListened).ToList(),
        _ => _episodes.ToList()
    };

    private async Task ConfirmDeleteEpisode()
    {
        var episode = _deletingEpisode;
        if (episode is null) return;
        _deletingEpisode = null;
        try
        {
            var playingThis = Player.Episode?.Id == episode.Id;
            var selectingThis = _selected?.Id == episode.Id;

            var before = VisibleListForFilter();
            var idx = before.FindIndex(e => e.Id == episode.Id);

            await EpisodeStates.DeleteAsync(episode);
            _episodes = _episodes.Where(e => e.Id != episode.Id).ToList();
            _savedEpisodes.RemoveAll(e => e.Id == episode.Id);

            var after = VisibleListForFilter();
            Episode? nextSelected = after.Count == 0
                ? null
                : after[Math.Clamp(idx >= 0 ? idx : 0, 0, after.Count - 1)];

            if (playingThis)
                Player.Clear();

            if (selectingThis)
            {
                _selected = nextSelected;
                if (nextSelected is not null)
                {
                    await LoadStoryAsync();
                    if (playingThis && Player.Episode is null && _selected is not null)
                        await Player.LoadAsync(_selected);
                }
                else
                {
                    _showReader = false;
                }
            }
            else if (playingThis && _selected is not null)
            {
                await Player.LoadAsync(_selected);
            }

            Toasts.Show("Deleted post");
        }
        catch (Exception)
        {
            Toasts.Show("Couldn't delete this post. Try again.");
        }
    }
}
