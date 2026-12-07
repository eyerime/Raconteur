namespace Raconteur.Services;

public interface IToastService
{
    string? Message { get; }
    event Action? Changed;
    void Show(string message);
}
