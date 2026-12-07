using Microsoft.AspNetCore.Components;
using Raconteur.Services;

namespace Raconteur.Components;

/// <summary>Base for components that must re-render whenever the player state changes.</summary>
public abstract class PlayerAwareComponent : ComponentBase, IDisposable
{
    [Inject] protected IPlayerService Player { get; set; } = default!;

    protected override void OnInitialized() => Player.Changed += OnPlayerChanged;

    private void OnPlayerChanged() => _ = InvokeAsync(StateHasChanged);

    public virtual void Dispose() => Player.Changed -= OnPlayerChanged;
}
