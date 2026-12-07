using Raconteur.Models;

namespace Raconteur.Services.Mock;

public sealed class MockSettingsService : ISettingsService
{
    public UserSettings Current { get; } = new();
    public Task SaveAsync() => Task.CompletedTask; // persisted to Supabase in segment 3
}
