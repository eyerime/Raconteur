using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Owns the play queue and playback state. Segment 1 ships a simulated implementation (a timer);
/// segment 2 swaps it for one backed by speechSynthesis. The UI only talks to this interface.
/// </summary>
public interface IPlayerService
{
    event Action? Changed;

    Episode? Episode { get; }
    IReadOnlyList<Segment> Queue { get; }
    int SegmentIndex { get; }
    Segment? CurrentSegment { get; }
    bool IsPlaying { get; }
    bool Started { get; }
    bool Buffering { get; }
    bool HasError { get; }
    int Elapsed { get; }

    /// <summary>Prepares the queue for an episode without starting playback.</summary>
    Task LoadAsync(Episode episode);
    Task PlayEpisodeAsync(Episode episode);
    Task PlayFromCommentAsync(Episode selected, string commentId);
    Task RebuildQueueAsync();

    void Toggle();
    void Retry();
    void Seek(int deltaSeconds);
    void Previous();
    void Next();
    void GoTo(int index);
    void RemoveAt(int index);
    void Move(int index, int delta);
}
