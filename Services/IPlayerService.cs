using Raconteur.Models;

namespace Raconteur.Services;

/// <summary>
/// Owns the play queue and playback state. The UI only talks to this interface.
/// Implemented by PlayerQueueService on top of the browser's speech engine.
/// </summary>
public interface IPlayerService
{
    event Action? Changed;

    Episode? Episode { get; }
    IReadOnlyList<Segment> Queue { get; }
    int SegmentIndex { get; }
    Segment? CurrentSegment { get; }
    /// <summary>Character range [Start, End) currently being spoken inside CurrentSegment.Narration.</summary>
    (int Start, int End)? ActiveRange { get; }
    bool IsPlaying { get; }
    bool Started { get; }
    bool Buffering { get; }
    bool HasError { get; }
    string? ErrorMessage { get; }
    /// <summary>Estimated seconds spoken in the current segment, at the current speed.</summary>
    int Elapsed { get; }
    /// <summary>Estimated length of the current segment in seconds, at the current speed.</summary>
    int Duration { get; }

    /// <summary>Prepares the queue for an episode without starting playback.</summary>
    Task LoadAsync(Episode episode);
    void Clear();
    Task PlayEpisodeAsync(Episode episode);
    Task PlayFromCommentAsync(Episode selected, string commentId);
    /// <summary>Rebuilds the queue after the "narrate comments" mode changes. Current speech continues.</summary>
    Task RebuildQueueAsync();
    /// <summary>Call after speed, volume, or voice changed: restarts the current sentence with the new settings.</summary>
    void ApplySettings();

    void Toggle();
    void Retry();
    void Seek(int deltaSeconds);
    void Previous();
    void Next();
    void GoTo(int index);
    void RemoveAt(int index);
    void Move(int index, int delta);
}
