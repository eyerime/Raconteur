using Microsoft.JSInterop;

namespace Raconteur.Services;

public interface IDomInterop
{
    Task ScrollIntoViewAsync(string elementId);
    Task ScrollIntoViewIfNeededAsync(string elementId);
    Task<string?> GetStorageAsync(string key);
    Task SetStorageAsync(string key, string value);
    Task RemoveStorageAsync(string key);
}

public sealed class DomInterop(IJSRuntime js) : IDomInterop
{
    public async Task ScrollIntoViewAsync(string elementId)
    {
        try { await js.InvokeVoidAsync("raconteur.scrollIntoView", elementId); }
        catch (JSException) { /* scrolling is cosmetic, never fail the UI for it */ }
    }

    public async Task ScrollIntoViewIfNeededAsync(string elementId)
    {
        try { await js.InvokeVoidAsync("raconteur.scrollIntoViewIfNeeded", elementId); }
        catch (JSException) { /* scrolling is cosmetic, never fail the UI for it */ }
    }

    public async Task<string?> GetStorageAsync(string key)
    {
        try { return await js.InvokeAsync<string?>("raconteur.getStorage", key); }
        catch (JSException) { return null; }
    }

    public async Task SetStorageAsync(string key, string value)
    {
        try { await js.InvokeVoidAsync("raconteur.setStorage", key, value); }
        catch (JSException) { /* ignore storage restrictions */ }
    }

    public async Task RemoveStorageAsync(string key)
    {
        try { await js.InvokeVoidAsync("raconteur.removeStorage", key); }
        catch (JSException) { /* ignore storage restrictions */ }
    }
}
