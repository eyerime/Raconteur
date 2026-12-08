using Microsoft.AspNetCore.Components;
using Raconteur.Models;
using Raconteur.Services;

namespace Raconteur.Components;

public partial class CommentList
{
    private static readonly (CommentSort Value, string Label)[] SortOptions =
        { (CommentSort.Top, "Top"), (CommentSort.New, "New"), (CommentSort.OpOnly, "OP only") };
    private static readonly (ReplyDepth Value, string Label)[] DepthOptions =
        { (ReplyDepth.TopLevelOnly, "Top-level only"), (ReplyDepth.WithReplies, "With replies") };
    private static readonly (NarrateMode Value, string Label)[] ModeOptions =
        { (NarrateMode.Off, "Off"), (NarrateMode.Top5, "Top 5"), (NarrateMode.Top10, "Top 10") };

    private LoadStatus _status = LoadStatus.Loading;
    private string _error = string.Empty;
    private IReadOnlyList<Comment> _all = Array.Empty<Comment>();
    private CommentSort _sort = CommentSort.Top;
    private ReplyDepth _depth = ReplyDepth.WithReplies;
    private readonly HashSet<string> _collapsed = new();
    private string? _lastScrolledId;

    [Inject] private ICommentService Comments { get; set; } = default!;
    [Inject] private IDomInterop Dom { get; set; } = default!;

    [Parameter, EditorRequired] public string EpisodeId { get; set; } = "";
    [Parameter] public NarrateMode Mode { get; set; }
    [Parameter] public EventCallback<NarrateMode> ModeChanged { get; set; }
    [Parameter] public string? ActiveId { get; set; }
    [Parameter] public (int Start, int End)? ActiveRange { get; set; }
    [Parameter] public bool ActivePaused { get; set; }
    [Parameter] public HostDigest? Digest { get; set; }
    [Parameter] public EventCallback<string> OnPlay { get; set; }

    private Comment? UpdateComment => _all.FirstOrDefault(c => c.IsUpdate);
    private bool ShowReplies => _depth == ReplyDepth.WithReplies && _sort != CommentSort.OpOnly;

    private Dictionary<string, string>? PickReasonMap =>
        Digest is { IsAiGenerated: true, Picks.Count: > 0 }
            ? Digest.Picks.GroupBy(p => p.CommentId).ToDictionary(g => g.Key, g => g.First().Reason)
            : null;

    private List<Comment> VisibleComments
    {
        get
        {
            var list = _sort == CommentSort.OpOnly ? _all.Where(c => c.IsOP) : _all.Where(c => c.Depth == 0);
            if (_sort == CommentSort.New) return list.OrderBy(c => c.Mins).ToList();

            if (_sort == CommentSort.Top && Digest is { IsAiGenerated: true, Picks.Count: > 0 })
            {
                var rank = Digest.Picks
                    .Select((p, idx) => (p.CommentId, idx))
                    .GroupBy(x => x.CommentId)
                    .ToDictionary(g => g.Key, g => g.First().idx);

                return list
                    .OrderBy(c => rank.TryGetValue(c.Id, out var r) ? r : int.MaxValue)
                    .ThenByDescending(c => c.Score)
                    .ToList();
            }

            return list.OrderByDescending(c => c.Score).ToList();
        }
    }

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        _status = LoadStatus.Loading;
        StateHasChanged();
        try
        {
            _all = await Comments.GetCommentsAsync(EpisodeId);
            _status = LoadStatus.Ready;
        }
        catch (CommentException ex)
        {
            _error = ex.Message;
            _status = LoadStatus.Error;
        }
        catch (Exception)
        {
            // Never show raw exceptions to the user.
            _error = "Comments failed to load. The story is still available.";
            _status = LoadStatus.Error;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Scroll the narrated comment into view once per change of the active comment.
        if (ActiveId is null) { _lastScrolledId = null; return; }
        if (_status == LoadStatus.Ready && ActiveId != _lastScrolledId)
        {
            _lastScrolledId = ActiveId;
            await Dom.ScrollIntoViewAsync($"comment-{ActiveId}");
        }
    }

    private Task JumpToUpdateAsync() =>
        UpdateComment is null ? Task.CompletedTask : Dom.ScrollIntoViewAsync($"comment-{UpdateComment.Id}");

    private void ShowAllComments() => _sort = CommentSort.Top;

    private void ToggleCollapsed(string id)
    {
        if (!_collapsed.Remove(id)) _collapsed.Add(id);
    }
}
