namespace Raconteur.Helpers;

public static class Format
{
    public static string Score(int n) => n >= 1000 ? $"{n / 1000.0:0.0}k" : n.ToString();

    public static string RelTime(int minutes) =>
        minutes < 60 ? $"{minutes}m ago" : $"{(int)Math.Round(minutes / 60.0)}h ago";

    public static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

    public static string ModeLabel(Models.NarrateMode m) => m switch
    {
        Models.NarrateMode.Top5 => "Top 5",
        Models.NarrateMode.Top10 => "Top 10",
        _ => "Off"
    };

    public static int ModeCount(Models.NarrateMode m) => m switch
    {
        Models.NarrateMode.Top5 => 5,
        Models.NarrateMode.Top10 => 10,
        _ => 0
    };
}
