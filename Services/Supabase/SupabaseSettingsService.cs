using Raconteur.Models;

namespace Raconteur.Services.Supabase;

public sealed class SupabaseSettingsService(SupabaseClient client) : ISettingsService
{
    private bool _loaded;

    public UserSettings Current { get; } = new();
    public event Action? Changed;

    public async Task LoadAsync()
    {
        if (_loaded) return;
        try
        {
            var rows = await client.RestGetAsync<List<SettingsRow>>(
                "user_settings?select=playback_speed,volume,voice,narrate_mode,font_size&limit=1");
            if (rows.Count > 0)
            {
                var r = rows[0];
                Current.PlaybackSpeed = r.PlaybackSpeed > 0 ? r.PlaybackSpeed : 1.0;
                Current.Volume = Math.Clamp(r.Volume, 0.0, 1.0);
                Current.Voice = r.Voice ?? string.Empty;
                Current.Mode = Enum.TryParse<NarrateMode>(r.NarrateMode, out var mode) ? mode : NarrateMode.Off;
                Current.FontSize = Math.Clamp(r.FontSize, 14, 28);
                Changed?.Invoke();
            }
            _loaded = true;
        }
        catch
        {
            // Keep default settings if network/table is temporarily unavailable.
        }
    }

    public async Task SaveAsync()
    {
        await client.EnsureSessionAsync();
        await client.RestPostAsync(
            "user_settings?on_conflict=user_id",
            new
            {
                user_id = client.UserId,
                playback_speed = Current.PlaybackSpeed,
                volume = Math.Clamp(Current.Volume, 0.0, 1.0),
                voice = Current.Voice,
                narrate_mode = Current.Mode.ToString(),
                font_size = Current.FontSize,
                updated_at = DateTimeOffset.UtcNow
            },
            prefer: "resolution=merge-duplicates");
    }

    private sealed class SettingsRow
    {
        public double PlaybackSpeed { get; set; } = 1.0;
        public double Volume { get; set; } = 1.0;
        public string? Voice { get; set; }
        public string? NarrateMode { get; set; }
        public int FontSize { get; set; } = 18;
    }
}
