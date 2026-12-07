using Microsoft.JSInterop;

namespace Raconteur.Services;

public interface IDomInterop
{
    Task ScrollIntoViewAsync(string elementId);
}

public sealed class DomInterop(IJSRuntime js) : IDomInterop
{
    public async Task ScrollIntoViewAsync(string elementId)
    {
        try { await js.InvokeVoidAsync("raconteur.scrollIntoView", elementId); }
        catch (JSException) { /* scrolling is cosmetic, never fail the UI for it */ }
    }
}
