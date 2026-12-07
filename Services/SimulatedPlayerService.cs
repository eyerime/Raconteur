using Raconteur.Helpers;
using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Segment 1 stand-in for real narration: a one-second timer advances "elapsed" so every player
/// state (buffering, playing, paused, error, finished) can be tested. Episode e4 fails once on purpose.
/// </summary>
public sealed class SimulatedPlayerService(ICommentService comments, ISettingsService settings) : IPlayerService, IDisposable
{
    private List<Segment> _queue = new();
    private CancellationTokenSource? _cts;
    private readonly HashSet<string> _failedOnce = new();

    public event Action? Changed;

    public Episode? Episode { get; private set; }
    public IReadOnlyList<Segment> Queue => _queue;
    public int SegmentIndex { get; private set; }
    public Segment? CurrentSegment => SegmentIndex >= 0 && SegmentIndex < _queue.Count ? _queue[SegmentIndex] : null;
    public bool IsPlaying { get; private set; }
    public bool Started { get; private set; }
    public bool Buffering { get; private set; }
    public bool HasError { get; private set; }
    public int Elapsed { get; private set; }

    // ---- loading / queue building ----

    public async Task LoadAsync(Episode episode)
    {
        await SetEpisodeAsync(episode);
        Changed?.Invoke();
    }

    public async Task PlayEpisodeAsync(Episode episode)
    {
        await SetEpisodeAsync(episode);
        StartPlayback();
    }

    private async Task SetEpisodeAsync(Episode episode)
    {
        Halt();
        Episode = episode;
        _queue = await BuildQueueAsync(episode, settings.Current.Mode);
        SegmentIndex = 0;
        Elapsed = 0;
        Started = false;
        HasError = false;
    }

    public async Task RebuildQueueAsync()
    {
        if (Episode is null) return;
        var current = CurrentSegment;
        var next = await BuildQueueAsync(Episode, settings.Current.Mode);
        var idx = current is null ? -1 : next.FindIndex(s => s.Id == current.Id);
        _queue = next;
        if (idx >= 0) SegmentIndex = idx;
        else { SegmentIndex = 0; Elapsed = 0; }
        Changed?.Invoke();
    }

    public async Task PlayFromCommentAsync(Episode selected, string commentId)
    {
        var idx = Episode?.Id == selected.Id ? _queue.FindIndex(s => s.CommentId == commentId) : -1;
        if (idx >= 0)
        {
            GoTo(idx);
            if (!IsPlaying) StartPlayback();
            return;
        }

        var tops = (await TopCommentsAsync(selected.Id)).ToList();
        var start = Math.Max(0, tops.FindIndex(c => c.Id == commentId));
        var mode = settings.Current.Mode;
        var count = mode == NarrateMode.Off ? 5 : Format.ModeCount(mode);

        Halt();
        Episode = selected;
        _queue = tops.Skip(start).Take(count).Select(CommentSegment).ToList();
        SegmentIndex = 0;
        Elapsed = 0;
        HasError = false;
        StartPlayback();
    }

    private async Task<List<Segment>> BuildQueueAsync(Episode ep, NarrateMode mode)
    {
        var list = new List<Segment>
        {
            new() { Id = $"{ep.Id}-story", Kind = SegmentKind.Story, EpisodeId = ep.Id, Title = ep.Title, Seconds = ep.Minutes * 60 }
        };
        var n = Format.ModeCount(mode);
        if (n > 0) list.AddRange((await TopCommentsAsync(ep.Id)).Take(n).Select(CommentSegment));
        return list;
    }

    private async Task<IReadOnlyList<Comment>> TopCommentsAsync(string episodeId)
    {
        try { return await comments.GetTopLevelAsync(episodeId); }
        catch (CommentException) { return Array.Empty<Comment>(); } // story still plays without comments
    }

    private static Segment CommentSegment(Comment c) => new()
    {
        Id = c.Id, Kind = SegmentKind.Comment, EpisodeId = c.EpisodeId, CommentId = c.Id,
        Author = c.Author, Text = c.Text,
        Seconds = Math.Max(12, (int)Math.Round(c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length * 0.4))
    };

    // ---- transport ----

    public void Toggle()
    {
        if (IsPlaying) { Halt(); Changed?.Invoke(); return; }
        if (CurrentSegment is null) { SegmentIndex = 0; Elapsed = 0; }
        StartPlayback();
    }

    public void Retry() => StartPlayback();

    public void Seek(int deltaSeconds)
    {
        var cur = CurrentSegment;
        if (cur is null) return;
        Elapsed = Math.Clamp(Elapsed + deltaSeconds, 0, cur.Seconds);
        Changed?.Invoke();
    }

    public void Previous()
    {
        if (Elapsed > 3 || SegmentIndex == 0) { Elapsed = 0; Changed?.Invoke(); }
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
        Elapsed = 0;
        Changed?.Invoke();
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _queue.Count) return;
        _queue.RemoveAt(index);
        if (index < SegmentIndex) SegmentIndex--;
        else if (index == SegmentIndex)
        {
            Elapsed = 0;
            if (SegmentIndex >= _queue.Count) { Halt(); SegmentIndex = _queue.Count; }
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

    // ---- simulation loop ----

    private void StartPlayback()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        HasError = false;
        Started = true;
        IsPlaying = true;
        Buffering = true;
        Changed?.Invoke();
        _ = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(900, ct); // brief buffering
            Buffering = false;
            if (Episode?.Id == "e4" && _failedOnce.Add("e4"))
            {
                IsPlaying = false;
                HasError = true; // demo: audio error state, works on retry
                Changed?.Invoke();
                return;
            }
            Changed?.Invoke();
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct);
                Tick();
            }
        }
        catch (OperationCanceledException) { /* paused or replaced */ }
    }

    private void Tick()
    {
        if (!IsPlaying || Buffering) return;
        Elapsed++;
        var cur = CurrentSegment;
        if (cur is not null && Elapsed >= cur.Seconds)
        {
            Next();
            return;
        }
        Changed?.Invoke();
    }

    private void Finish()
    {
        Halt();
        SegmentIndex = _queue.Count;
        Elapsed = 0;
        Changed?.Invoke();
    }

    /// <summary>Stops the timer and clears the playing flags (no event raised).</summary>
    private void Halt()
    {
        _cts?.Cancel();
        _cts = null;
        IsPlaying = false;
        Buffering = false;
    }

    public void Dispose() => _cts?.Cancel();
}
