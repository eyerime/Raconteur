using System.Globalization;
using Microsoft.AspNetCore.Components;
using Raconteur.Models;

namespace Raconteur.Components;

public partial class AudioPlayer
{
    private const string RetryBtn = "h-7 shrink-0 rounded-full border border-line px-3 text-xs font-medium text-muted hover:bg-raised hover:text-fg";

    private bool _queueOpen;
    private bool _expanded;
    private bool _sheet;

    [Parameter] public string ChannelName { get; set; } = "";

    private Segment? Cur => Player.CurrentSegment;
    private int Total => Player.Duration;
    private string PercentStyle =>
        (Cur is null ? 0 : Math.Min(100, Player.Elapsed * 100.0 / Total)).ToString("0.##", CultureInfo.InvariantCulture);

    private string SegmentLabel
    {
        get
        {
            if (Cur is null) return "";
            if (Cur.Kind == SegmentKind.Story) return "Story";
            if (Cur.Kind == SegmentKind.Recap) return "Story recap";
            if (Cur.Kind == SegmentKind.CommentsDigest) return "Comments digest";
            var comments = Player.Queue.Where(s => s.Kind == SegmentKind.Comment).ToList();
            return $"Comment {comments.IndexOf(Cur) + 1} of {comments.Count}, {Cur.Author}";
        }
    }

    private string Label =>
        Player.HasError ? (Player.ErrorMessage ?? "Couldn't play audio")
        : Cur is null ? "Queue finished"
        : Player.Buffering ? "Buffering…"
        : !Player.Started ? "Ready to play"
        : !Player.IsPlaying ? $"Paused · {SegmentLabel}"
        : Cur.Kind == SegmentKind.Story ? "Playing story"
        : Cur.Kind == SegmentKind.Recap ? "Playing recap"
        : Cur.Kind == SegmentKind.CommentsDigest ? "Playing comments digest"
        : SegmentLabel;

    private void MoveSegment((int Index, int Delta) move) => Player.Move(move.Index, move.Delta);
    private void ToggleQueue() => _queueOpen = !_queueOpen;
    private void CloseQueue() => _queueOpen = false;
    private void CloseSheet() => _sheet = false;
}
