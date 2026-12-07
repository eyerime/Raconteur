using Microsoft.JSInterop;
using Raconteur.Models;

namespace Raconteur.Services;

public sealed class NarratorService(IJSRuntime js) : INarratorService, IDisposable
{
    private Task<bool>? _init;
    private DotNetObjectReference<NarratorService>? _self;

    public bool IsSupported { get; private set; }
    public event Action<int, double, int, int>? ChunkStarted;
    public event Action<int>? Ended;
    public event Action<int, string>? Failed;

    public async Task InitializeAsync()
    {
        _init ??= InitCoreAsync();
        IsSupported = await _init;
    }

    private async Task<bool> InitCoreAsync()
    {
        try
        {
            _self = DotNetObjectReference.Create(this);
            return await js.InvokeAsync<bool>("raconteurNarrator.init", _self);
        }
        catch (Exception) { return false; }
    }

    public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
    {
        await InitializeAsync();
        if (!IsSupported) return Array.Empty<VoiceInfo>();
        try { return await js.InvokeAsync<VoiceInfo[]>("raconteurNarrator.getVoices"); }
        catch (Exception) { return Array.Empty<VoiceInfo>(); }
    }

    public async Task SpeakAsync(int generation, string text, double rate, double volume, string? voiceUri, double startFraction)
    {
        await InitializeAsync();
        if (!IsSupported)
            throw new NarratorException("This browser can't read aloud. Try Chrome, Edge or Firefox.");
        try
        {
            await js.InvokeVoidAsync("raconteurNarrator.speak", generation, text, rate, Math.Clamp(volume, 0.0, 1.0), voiceUri, startFraction);
        }
        catch (JSException ex)
        {
            throw new NarratorException("Couldn't play audio", ex);
        }
    }

    public Task PauseAsync() => CallAsync("pause");
    public Task ResumeAsync() => CallAsync("resume");
    public Task CancelAsync() => CallAsync("cancel");

    private async Task CallAsync(string function)
    {
        if (!IsSupported) return;
        try { await js.InvokeVoidAsync($"raconteurNarrator.{function}"); }
        catch (JSException) { /* controlling playback must never crash the UI */ }
    }

    [JSInvokable]
    public void OnChunkStart(int generation, double fraction, int startOffset, int endOffset) =>
        ChunkStarted?.Invoke(generation, fraction, startOffset, endOffset);

    [JSInvokable] public void OnEnd(int generation) => Ended?.Invoke(generation);
    [JSInvokable] public void OnError(int generation, string message) => Failed?.Invoke(generation, message);

    public void Dispose() => _self?.Dispose();
}
