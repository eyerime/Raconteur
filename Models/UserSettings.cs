namespace Raconteur.Models;

public enum NarrateMode { Off, Top5, Top10 }

/// <summary>Maps to the user_settings table in segment 3.</summary>
public class UserSettings
{
    public double PlaybackSpeed { get; set; } = 1.0;
    public double Volume { get; set; } = 1.0; // 0.0 to 1.0
    public string Voice { get; set; } = ""; // voiceURI; empty = browser default
    public NarrateMode Mode { get; set; } = NarrateMode.Off;
    public int FontSize { get; set; } = 18;
}
