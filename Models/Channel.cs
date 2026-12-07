namespace Raconteur.Models;

/// <summary>A feed shown as a pill in the top bar (r/nosleep, or an imported RSS URL).</summary>
public record Channel(string Id, string Name, bool IsDefault, string? Url = null);
