using Raconteur.Models;

namespace Raconteur.Services;

public interface ISettingsService
{
    UserSettings Current { get; }
    Task SaveAsync();
}
