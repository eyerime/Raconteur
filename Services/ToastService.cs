namespace Raconteur.Services;

public sealed class ToastService : IToastService
{
    private CancellationTokenSource? _cts;
    public string? Message { get; private set; }
    public event Action? Changed;

    public void Show(string message)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        Message = message;
        Changed?.Invoke();
        _ = HideLaterAsync(_cts.Token);
    }

    private async Task HideLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(3500, ct);
            Message = null;
            Changed?.Invoke();
        }
        catch (OperationCanceledException) { /* a newer toast replaced this one */ }
    }
}
