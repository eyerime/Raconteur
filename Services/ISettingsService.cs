using Raconteur.Models;

namespace Raconteur.Services;

public interface ISettingsService
{
    UserSettings Current { get; }
    event Action? Changed;
    Task LoadAsync();
    Task SaveAsync();
}
