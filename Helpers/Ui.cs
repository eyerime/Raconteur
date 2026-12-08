namespace Raconteur.Helpers;

/// <summary>Shared Tailwind class strings reused across components (from the Figma export).</summary>
public static class Ui
{
    public const string RetryBtn = "h-9 shrink-0 rounded-full border border-line px-4 text-sm font-medium text-muted transition-all duration-150 hover:bg-raised hover:text-fg active:scale-[0.98]";
    public const string PrimaryBtn = "h-10 rounded-full bg-accent px-5 text-sm font-semibold text-white transition-all duration-150 hover:bg-accent-hover active:scale-[0.98] disabled:opacity-50";
    public const string GhostBtn = "h-10 rounded-full px-5 text-sm font-medium text-muted transition-all duration-150 hover:bg-raised hover:text-fg active:scale-[0.98]";
    public const string Panel = "w-full rounded-t-2xl border border-line bg-surface p-5 shadow-2xl shadow-black/60 md:rounded-2xl md:p-6";
    public const string OpChip = "rounded-full bg-accent/15 px-2 py-0.5 text-[11px] font-semibold text-accent";
}
