using Raconteur.Helpers;
using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Queue and playback state machine on top of INarratorService.
/// The speech engine cannot seek, so position is tracked as a fraction (0..1) of the current segment's text:
/// a 1-second ticker advances it smoothly and each spoken sentence re-syncs it. Seeking restarts speech
/// from the sentence at the target fraction. Every speech request carries a generation number so late
/// callbacks from cancelled speech are ignored.
/// </summary>
public sealed class PlayerQueueService : IPlayerService, IDisposable
{
    private readonly ICommentService _comments;
    private readonly ISettingsService _settings;
    private readonly INarratorService _narrator;
    private readonly IEpisodeStateService _states;
    private readonly IHostDigestService _host;

    private List<Segment> _queue = new();
    private int _gen;
    private double _progress;       // 0..1 within the current segment
    private bool _hasUtterance;     // speech exists (playing or natively paused)
    private Task? _ticker;
    private bool _disposed;

    public PlayerQueueService(
        ICommentService comments,
        ISettingsService settings,
        INarratorService narrator,
        IEpisodeStateService states,
        IHostDigestService host)
    {
        _comments = comments;
        _settings = settings;
        _narrator = narrator;
        _states = states;
        _host = host;
        _narrator.ChunkStarted += OnChunkStarted;
        _narrator.Ended += OnEnded;
        _narrator.Failed += OnFailed;
        _host.Changed += OnHostChanged;
    }

    public event Action? Changed;

    public Episode? Episode { get; private set; }
    public IReadOnlyList<Segment> Queue => _queue;
    public int SegmentIndex { get; private set; }
    public Segment? CurrentSegment => SegmentIndex >= 0 && SegmentIndex < _queue.Count ? _queue[SegmentIndex] : null;
    public (int Start, int End)? ActiveRange { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool Started { get; private set; }
    public bool Buffering { get; private set; }
    public bool HasError { get; private set; }
    public string? ErrorMessage { get; private set; }

    public int Duration
    {
        get
        {
            var seg = CurrentSegment;
            if (seg is null) return 1;
            var rate = Math.Max(0.1, _settings.Current.PlaybackSpeed);
            return Math.Max(1, (int)Math.Round(seg.Seconds / rate));
        }
    }

    public int Elapsed => (int)(_progress * Duration);

    // ---- loading / queue building ----

    public async Task LoadAsync(Episode episode)
    {
        await SetEpisodeAsync(episode);
        Changed?.Invoke();
    }

    public void Clear()
    {
        StopSpeech();
        Episode = null;
        _queue = new();
        SegmentIndex = 0;
        _progress = 0;
        ActiveRange = null;
        Started = false;
        HasError = false;
        ErrorMessage = null;
        Changed?.Invoke();
    }

    public async Task PlayEpisodeAsync(Episode episode)
    {
        await SetEpisodeAsync(episode);
        _ = TriggerHostPrefetchAsync(episode);
        await SpeakAsync(0);
    }

    private async Task SetEpisodeAsync(Episode episode)
    {
        StopSpeech();
        Episode = episode;
        _queue = await BuildQueueAsync(episode, _settings.Current.Mode);
        SegmentIndex = 0;
        _progress = 0;
        ActiveRange = null;
        Started = false;
        HasError = false;
        ErrorMessage = null;
    }

    public async Task PlayFromCommentAsync(Episode selected, string commentId)
    {
        var idx = Episode?.Id == selected.Id ? _queue.FindIndex(s => s.CommentId == commentId) : -1;
        if (idx >= 0)
        {
            SegmentIndex = idx;
            _progress = 0;
            ActiveRange = null;
            await SpeakAsync(0);
            return;
        }

        var tops = OrderComments(selected.Id, await AllCommentsAsync(selected.Id)).ToList();
        var start = Math.Max(0, tops.FindIndex(c => c.Id == commentId));
        var mode = _settings.Current.Mode;
        var count = mode == NarrateMode.Off ? 5 : Format.ModeCount(mode);

        StopSpeech();
        Episode = selected;
        _queue = tops.Skip(start).Take(count).Select(CommentSegment).ToList();
        SegmentIndex = 0;
        _progress = 0;
        ActiveRange = null;
        await SpeakAsync(0);
    }

    public async Task RebuildQueueAsync()
    {
        var ep = Episode;
        if (ep is null) return;

        var current = CurrentSegment;
        var prevNarration = current?.Narration;
        var next = await BuildQueueAsync(ep, _settings.Current.Mode);
        if (Episode?.Id != ep.Id) return; // episode switched while awaiting comments

        var idx = current is null ? -1 : next.FindIndex(s => s.Id == current.Id);
        _queue = next;

        if (idx >= 0)
        {
            SegmentIndex = idx;
            if (IsPlaying && current is not null && next[idx].Kind == SegmentKind.CommentsDigest &&
                !string.Equals(prevNarration, next[idx].Narration, StringComparison.Ordinal))
            {
                _progress = 0;
                ActiveRange = null;
                _ = SpeakAsync(0);
                return;
            }
            Changed?.Invoke();
        }
        else if (Started && current is null && next.Count > 1)
        {
            // E.g. user was at Queue finished and just enabled Smart mode; stage the new host segment without auto-playing.
            SegmentIndex = 1;
            _progress = 0;
            ActiveRange = null;
            Changed?.Invoke();
        }
        else
        {
            SegmentIndex = 0;
            _progress = 0;
            ActiveRange = null;
            ApplyPosition();
        }

        if (IsPlaying && Episode is not null)
            _ = TriggerHostPrefetchAsync(Episode);
    }

    private async Task<List<Segment>> BuildQueueAsync(Episode ep, NarrateMode mode)
    {
        var story = NarrationText.ForStory(ep);
        var list = new List<Segment>
        {
            new()
            {
                Id = $"{ep.Id}-story", Kind = SegmentKind.Story, EpisodeId = ep.Id, Title = ep.Title,
                Narration = story, Seconds = NarrationText.EstimateSeconds(story)
            }
        };

        var digest = _host.GetDigest(ep.Id);
        var useHost = _host.IsHostActive || digest is not null;
        var modeCount = Format.ModeCount(mode);

        IReadOnlyList<Comment>? allComments = null;
        if (useHost || modeCount > 0)
            allComments = await AllCommentsAsync(ep.Id);

        if (useHost)
        {
            digest ??= _host.BuildFallback(ep, allComments ?? Array.Empty<Comment>());
            var digestNarration = NarrationText.ForDigest(digest);
            list.Add(new Segment
            {
                Id = $"{ep.Id}-digest",
                Kind = SegmentKind.CommentsDigest,
                EpisodeId = ep.Id,
                Title = "Comments & OP update",
                Author = digest.IsAiGenerated ? "Host · Smart AI" : "Host",
                Text = $"{digest.CommentsSummary} {digest.OpStatus}",
                Narration = digestNarration,
                Seconds = NarrationText.EstimateSeconds(digestNarration)
            });
        }

        // When Smart mode is active and NarrateMode is Off, queue up to 5 AI/host-picked storytelling comments automatically.
        var commentCount = modeCount > 0
            ? modeCount
            : (useHost && digest is not null && digest.Picks.Count > 0 ? Math.Min(5, digest.Picks.Count) : 0);

        if (commentCount > 0)
        {
            var ordered = OrderComments(ep.Id, allComments ?? Array.Empty<Comment>(), digest);
            list.AddRange(ordered.Take(commentCount).Select(CommentSegment));
        }
        return list;
    }

    private IReadOnlyList<Comment> OrderComments(string episodeId, IReadOnlyList<Comment> allComments, HostDigest? digest = null)
    {
        var topLevel = allComments.Where(c => c.Depth == 0).OrderByDescending(c => c.Score).ToList();
        digest ??= _host.GetDigest(episodeId);
        if (digest is null || digest.Picks.Count == 0) return topLevel;

        var byId = topLevel.ToDictionary(c => c.Id);
        var ordered = new List<Comment>(topLevel.Count);
        var seen = new HashSet<string>();

        foreach (var pick in digest.Picks)
        {
            if (byId.TryGetValue(pick.CommentId, out var c) && seen.Add(c.Id))
                ordered.Add(c);
        }
        foreach (var c in topLevel)
        {
            if (seen.Add(c.Id))
                ordered.Add(c);
        }
        return ordered;
    }

    private async Task<IReadOnlyList<Comment>> AllCommentsAsync(string episodeId)
    {
        try { return await _comments.GetCommentsAsync(episodeId); }
        catch (CommentException) { return Array.Empty<Comment>(); } // the story still plays without comments
    }

    private async Task TriggerHostPrefetchAsync(Episode ep)
    {
        if (!_host.IsHostActive || ep.Paragraphs.Count == 0) return;
        var comments = await AllCommentsAsync(ep.Id);
        if (Episode?.Id == ep.Id)
            _host.PrepareInBackground(ep, comments);
    }

    private void OnHostChanged() => _ = RebuildQueueAsync();

    private static Segment CommentSegment(Comment c)
    {
        var narration = NarrationText.ForComment(c);
        return new()
        {
            Id = c.Id, Kind = SegmentKind.Comment, EpisodeId = c.EpisodeId, CommentId = c.Id,
            Author = c.Author, Text = c.Text, Narration = narration, Seconds = NarrationText.EstimateSeconds(narration)
        };
    }

    // ---- transport ----

    public void Toggle()
    {
        if (IsPlaying)
        {
            // speechSynthesis.pause() is unreliable on Linux (speech-dispatcher keeps talking), so pausing
            // cancels the speech instead. Resuming restarts from the sentence at the saved progress.
            _gen++;
            _hasUtterance = false;
            IsPlaying = false;
            Buffering = false;
            _ = _narrator.CancelAsync();
            Changed?.Invoke();
            return;
        }

        if (CurrentSegment is null) { SegmentIndex = 0; _progress = 0; ActiveRange = null; _hasUtterance = false; }

        if (_hasUtterance)
        {
            IsPlaying = true;
            Started = true;
            _ = _narrator.ResumeAsync();
            Changed?.Invoke();
        }
        else
        {
            if (Episode is not null)
                _ = TriggerHostPrefetchAsync(Episode);
            _ = SpeakAsync(_progress);
        }
    }

    public void Retry() => _ = SpeakAsync(_progress);

    public void Seek(int deltaSeconds)
    {
        if (CurrentSegment is null) return;
        var target = _progress + deltaSeconds / (double)Duration;
        if (target >= 1) { Next(); return; }
        _progress = Math.Max(0, target);
        if (!IsPlaying) ActiveRange = null;
        ApplyPosition();
    }

    public void Previous()
    {
        if (Elapsed > 3 || SegmentIndex == 0)
        {
            _progress = 0;
            if (!IsPlaying) ActiveRange = null;
            ApplyPosition();
        }
        else GoTo(SegmentIndex - 1);
    }

    public void Next()
    {
        if (SegmentIndex + 1 < _queue.Count) GoTo(SegmentIndex + 1);
        else Finish();
    }

    public void GoTo(int index)
    {
        if (_queue.Count == 0) return;
        SegmentIndex = Math.Clamp(index, 0, _queue.Count - 1);
        _progress = 0;
        ActiveRange = null;
        ApplyPosition();
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _queue.Count) return;
        _queue.RemoveAt(index);
        if (index < SegmentIndex) SegmentIndex--;
        else if (index == SegmentIndex)
        {
            _progress = 0;
            ActiveRange = null;
            if (SegmentIndex >= _queue.Count)
            {
                StopSpeech();
                SegmentIndex = _queue.Count;
            }
            else
            {
                ApplyPosition();
                return;
            }
        }
        Changed?.Invoke();
    }

    public void Move(int index, int delta)
    {
        var j = index + delta;
        if (index < 0 || index >= _queue.Count || j < 0 || j >= _queue.Count) return;
        (_queue[index], _queue[j]) = (_queue[j], _queue[index]);
        if (SegmentIndex == index) SegmentIndex = j;
        else if (SegmentIndex == j) SegmentIndex = index;
        Changed?.Invoke();
    }

    public void ApplySettings()
    {
        if (CurrentSegment is null) return;
        ApplyPosition();
    }

    // ---- speech control ----

    /// <summary>Continues from the current segment and progress: restarts speech if playing, otherwise stays paused there.</summary>
    private void ApplyPosition()
    {
        if (IsPlaying)
        {
            _ = SpeakAsync(_progress);
            return;
        }
        _gen++;
        _hasUtterance = false;
        _ = _narrator.CancelAsync();
        Changed?.Invoke();
    }

    private async Task SpeakAsync(double fraction)
    {
        var seg = CurrentSegment;
        if (seg is null) { Finish(); return; }

        var ep = Episode;
        var gen = ++_gen;
        _progress = Math.Clamp(fraction, 0, 0.99);
        HasError = false;
        ErrorMessage = null;
        Started = true;
        IsPlaying = true;
        Buffering = true;
        _hasUtterance = true;
        Changed?.Invoke();
        _ticker ??= TickLoopAsync();

        if (ep is not null && _host.IsHostActive)
        {
            if (seg.Kind == SegmentKind.CommentsDigest)
            {
                // Ensure comments + Gemini request have started, then wait briefly so TTS reads the AI result.
                await TriggerHostPrefetchAsync(ep);
                if (gen != _gen || Episode?.Id != ep.Id) return;
                await _host.WaitIfInFlightAsync(ep.Id, TimeSpan.FromSeconds(4));
                if (gen != _gen || Episode?.Id != ep.Id) return;
                _queue = await BuildQueueAsync(ep, _settings.Current.Mode);
                if (gen != _gen || Episode?.Id != ep.Id) return;
                seg = CurrentSegment;
                if (seg is null) { Finish(); return; }
                Changed?.Invoke();
            }
            else
            {
                _ = TriggerHostPrefetchAsync(ep);
            }
        }

        try
        {
            var voice = string.IsNullOrEmpty(_settings.Current.Voice) ? null : _settings.Current.Voice;
            await _narrator.SpeakAsync(gen, seg.Narration, _settings.Current.PlaybackSpeed, _settings.Current.Volume, voice, _progress);
        }
        catch (NarratorException ex)
        {
            Fail(gen, ex.Message);
            return;
        }
        _ = WatchStartAsync(gen);
    }

    /// <summary>If speech never starts (for example no voices installed), show the error state with Retry.</summary>
    private async Task WatchStartAsync(int gen)
    {
        await Task.Delay(6000);
        if (gen == _gen && Buffering) Fail(gen, "Couldn't play audio");
    }

    private void Fail(int gen, string message)
    {
        if (gen != _gen) return;
        _gen++;
        _hasUtterance = false;
        IsPlaying = false;
        Buffering = false;
        ActiveRange = null;
        HasError = true;
        ErrorMessage = message;
        _ = _narrator.CancelAsync();
        Changed?.Invoke();
    }

    private void StopSpeech()
    {
        _gen++;
        _hasUtterance = false;
        IsPlaying = false;
        Buffering = false;
        _ = _narrator.CancelAsync();
    }

    private void Finish()
    {
        StopSpeech();
        SegmentIndex = _queue.Count;
        _progress = 0;
        ActiveRange = null;
        Changed?.Invoke();
    }

    private void OnChunkStarted(int gen, double fraction, int startOffset, int endOffset)
    {
        if (gen != _gen) return;
        Buffering = false;
        _progress = Math.Clamp(fraction, 0, 0.99);
        ActiveRange = endOffset > startOffset ? (startOffset, endOffset) : null;
        Changed?.Invoke();
    }

    private void OnEnded(int gen) => _ = OnEndedAsync(gen);

    private async Task OnEndedAsync(int gen)
    {
        if (gen != _gen) return;
        _hasUtterance = false;
        ActiveRange = null;

        var finishedKind = CurrentSegment?.Kind;
        var episode = Episode;
        if (finishedKind == SegmentKind.Story && episode is not null)
        {
            _ = MarkListenedAsync(episode);
            if (_host.IsHostActive)
            {
                Buffering = true;
                Changed?.Invoke();
                await TriggerHostPrefetchAsync(episode);
                if (gen != _gen || Episode?.Id != episode.Id) return;
                await _host.WaitIfInFlightAsync(episode.Id, TimeSpan.FromSeconds(4));
                if (gen != _gen || Episode?.Id != episode.Id) return;
                _queue = await BuildQueueAsync(episode, _settings.Current.Mode);
                if (gen != _gen || Episode?.Id != episode.Id) return;
            }
        }

        if (SegmentIndex + 1 < _queue.Count)
        {
            SegmentIndex++;
            _progress = 0;
            await SpeakAsync(0);
        }
        else Finish();
    }

    private void OnFailed(int gen, string message) => Fail(gen, "Couldn't play audio");

    private async Task MarkListenedAsync(Episode episode)
    {
        try
        {
            await _states.SetListenedAsync(episode.Id);
            episode.IsListened = true;
            Changed?.Invoke();
        }
        catch (Exception) { /* not worth interrupting playback */ }
    }

    private async Task TickLoopAsync()
    {
        while (!_disposed)
        {
            await Task.Delay(1000);
            if (!IsPlaying || Buffering || CurrentSegment is null) continue;
            _progress = Math.Min(0.99, _progress + 1.0 / Duration);
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _narrator.ChunkStarted -= OnChunkStarted;
        _narrator.Ended -= OnEnded;
        _narrator.Failed -= OnFailed;
        _host.Changed -= OnHostChanged;
    }
}
