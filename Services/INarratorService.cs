namespace Raconteur.Services;

public record VoiceInfo(string VoiceUri, string Name, string Lang)
{
    public string Label => $"{Name} ({Lang})";
}

/// <summary>Wraps the browser speechSynthesis API (wwwroot/js/narrator.js).</summary>
public interface INarratorService
{
    bool IsSupported { get; }

    /// <summary>Raised when a chunk starts speaking: (generation, fraction, startOffset, endOffset).</summary>
    event Action<int, double, int, int>? ChunkStarted;
    /// <summary>Raised when the whole text has been spoken.</summary>
    event Action<int>? Ended;
    /// <summary>Raised when the speech engine reports an error: (generation, technical message).</summary>
    event Action<int, string>? Failed;

    Task InitializeAsync();
    Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync();
    /// <exception cref="Models.NarratorException">When speech is unavailable.</exception>
    Task SpeakAsync(int generation, string text, double rate, double volume, string? voiceUri, double startFraction);
    Task PauseAsync();
    Task ResumeAsync();
    Task CancelAsync();
}
