namespace Raconteur.Helpers;

public static class FeedUrlValidator
{
    private const string BadUrl = "That doesn't look like a valid URL. Start with https://";

    /// <summary>Returns a user-friendly error, or null when the URL is acceptable.</summary>
    public static string? Validate(string? raw, IEnumerable<string> existingNames)
    {
        var v = raw?.Trim();
        if (string.IsNullOrEmpty(v)) return "Enter an RSS feed URL.";
        if (!Uri.TryCreate(v, UriKind.Absolute, out var u)) return BadUrl;
        if ((u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || !u.Host.Contains('.')) return BadUrl;
        var host = HostOf(u);
        if (existingNames.Contains(host)) return "This feed is already in your channels.";
        return null;
    }

    public static string HostOf(Uri u) => u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
}
