using Raconteur.Models;

namespace Raconteur.Services.Mock;

/// <summary>
/// In-memory data seeded from the Figma placeholder content. Shared by the mock services in segment 1
/// and replaced by Supabase and the feed proxy in segment 3.
/// </summary>
public sealed class MockStore
{
    public List<Channel> Channels { get; } = new()
    {
        new("nosleep", "r/nosleep", true),
        new("tifu", "r/TIFU", true),
        new("aita", "r/AmItheAsshole", true),
    };

    public List<Episode> Episodes { get; } = SeedEpisodes();

    /// <summary>Keys of demo failures that already happened once (e.g. "feed:aita"), so Retry succeeds.</summary>
    public HashSet<string> FailedOnce { get; } = new();

    public HashSet<string> HiddenEpisodeIds { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<Comment> CommentsFor(string episodeId) => episodeId switch
    {
        "e1" => LighthouseComments(),
        "e6" => Array.Empty<Comment>(),
        _ => GenericComments(episodeId),
    };

    private static List<Episode> SeedEpisodes()
    {
        static Episode E(string id, string title, string author, string published, int minutes, bool listened, bool saved, string link, params string[] paragraphs) => new()
        {
            Id = id, ChannelId = "nosleep", Title = title, Author = author, Published = published, Minutes = minutes,
            IsListened = listened, IsSaved = saved, Link = link,
            Paragraphs = paragraphs.Length > 0 ? paragraphs.ToList() : new() { "Placeholder story text for this episode." }
        };

        return new()
        {
            E("e1", "I work the night shift at a lighthouse, and the light is not guiding ships", "u/harbor_lamp", "3h ago", 9, false, true, "reddit.com/r/nosleep/comments/1a2b3c",
                "I took the job because nobody else wanted it. The listing said the keeper's cottage came furnished, the pay was fair, and the only requirement was that I never leave the lamp room unattended between midnight and four. I thought it was a liability clause. I was wrong about that.",
                "The first week was quiet. The sea sat flat and black, and the beam swept across it in slow, patient circles. I read paperbacks, drank bad coffee, and logged the weather like the handbook told me to. On the eighth night, I noticed that the beam did not always land where the mechanism said it should.",
                "It would hesitate. Just for a second, at the same point on the horizon, as though something out there was holding it in place. I pulled up the maintenance log, and there, in the previous keeper's handwriting, was a single line repeated on every page: do not look back at it.",
                "I laughed at that, alone in the lamp room, and then the radio on the shelf clicked on by itself. A voice I knew very well, my own, said quietly, 'Please turn the light off. It's the wrong light.'",
                "I have not slept since. I'm posting this from the cottage, because the lamp room door is locked from the outside, and the beam has started to turn toward the land."),
            E("e2", "My daughter's imaginary friend knows things she shouldn't", "u/quiet_hollow", "7h ago", 12, false, false, "reddit.com/r/nosleep/comments/4d5e6f"),
            E("e3", "The last bus route never ends at the depot", "u/route_nine", "11h ago", 7, true, false, "reddit.com/r/nosleep/comments/7g8h9i"),
            E("e4", "Update: the neighbors who never blink moved in next door", "u/porchlight_88", "1d ago", 15, false, true, "reddit.com/r/nosleep/comments/0j1k2l"),
            E("e5", "I found a door in my basement that wasn't in the blueprints", "u/cellar_notes", "1d ago", 10, true, false, "reddit.com/r/nosleep/comments/3m4n5o"),
            E("e6", "Every mirror in the rental shows one extra person", "u/lease_agreement", "2d ago", 8, false, false, "reddit.com/r/nosleep/comments/6p7q8r"),
        };
    }

    private static Comment C(string ep, string id, string? parent, int depth, string author, bool op, int score, int mins, string text, bool update = false) => new()
    {
        Id = $"{ep}-{id}", EpisodeId = ep, ParentId = parent is null ? null : $"{ep}-{parent}",
        Author = author, IsOP = op, Score = score, Mins = mins, Text = text, Depth = depth, IsUpdate = update
    };

    private static List<Comment> LighthouseComments()
    {
        const string e = "e1";
        return new()
        {
            C(e, "c1", null, 0, "u/dockside_marge", false, 2431, 120, "The 'wrong light' line gave me chills. Please tell me you left the lamp room."),
            C(e, "c1a", "c1", 1, "u/harbor_lamp", true, 812, 95, "I tried. The door only opens inward now, and nothing on my side is pushing it."),
            C(e, "c1b", "c1a", 2, "u/night_owl_22", false, 214, 80, "Inward from which side??"),
            C(e, "c2", null, 0, "u/salt_and_rust", false, 1876, 150, "Lighthouse keeper logs are the scariest genre. That repeated line on every page is such a good detail."),
            C(e, "c2a", "c2", 1, "u/kestrel_ink", false, 304, 110, "Agreed. Whoever wrote it knew exactly what they were looking at."),
            C(e, "c3", null, 0, "u/harbor_lamp", true, 1544, 40, "UPDATE: The beam stopped turning toward land at dawn. The radio is silent now, but there is a new line in the log, in my own handwriting. It says: you were not the first to answer it.", true),
            C(e, "c4", null, 0, "u/mapmaker_jo", false, 932, 200, "Check the old charts for that stretch of coast. I'd bet there's a reason the light was built there."),
            C(e, "c5", null, 0, "u/tidal_wren", false, 655, 15, "Is the voice on the radio exactly your voice, or just close? That matters more than you'd think."),
            C(e, "c5a", "c5", 1, "u/harbor_lamp", true, 190, 10, "Exactly. Down to the cough I get in the morning."),
            C(e, "c6", null, 0, "u/ghostwriter_x", false, 410, 5, "Not sleeping and posting through it. Respect. Keep us updated."),
            C(e, "c7", null, 0, "u/lamp_oil", false, 203, 60, "Pay was fair, you said. What was the number? Asking for a friend."),
        };
    }

    private static List<Comment> GenericComments(string e) => new()
    {
        C(e, "c1", null, 0, "u/late_listener", false, 1210, 180, "Read this twice and it got worse the second time."),
        C(e, "c1a", "c1", 1, "u/story_lurker", false, 144, 150, "Same. The middle part is the one that stuck with me."),
        C(e, "c2", null, 0, "u/paper_moth", false, 980, 130, "This deserves a longer series. Please keep writing."),
        C(e, "c3", null, 0, "u/quill_and_ink", false, 744, 90, "The pacing is excellent. Nothing wasted."),
        C(e, "c4", null, 0, "u/rainy_window", false, 512, 45, "Listening to this on the commute was a mistake."),
        C(e, "c5", null, 0, "u/echo_chamber", false, 301, 20, "Subscribed for the next part."),
        C(e, "c6", null, 0, "u/marginalia", false, 120, 8, "Great work, thanks for sharing."),
    };
}
