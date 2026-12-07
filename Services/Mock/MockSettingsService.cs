using Raconteur.Models;

namespace Raconteur.Services.Mock;

public sealed class MockSettingsService : ISettingsService
{
    public UserSettings Current { get; } = new();
    public event Action? Changed { add { } remove { } }
    public Task LoadAsync() => Task.CompletedTask;
    public Task SaveAsync() => Task.CompletedTask;
}
