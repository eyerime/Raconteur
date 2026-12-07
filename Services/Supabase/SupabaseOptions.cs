namespace Raconteur.Services.Supabase;

public sealed class SupabaseOptions
{
    public string Url { get; set; } = string.Empty;
    public string AnonKey { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Url) &&
        !string.IsNullOrWhiteSpace(AnonKey) &&
        !Url.Contains("YOUR-PROJECT", StringComparison.OrdinalIgnoreCase) &&
        !AnonKey.Contains("YOUR-PUBLIC-ANON-KEY", StringComparison.OrdinalIgnoreCase);
}
