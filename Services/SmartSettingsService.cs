using System.Text.RegularExpressions;

namespace Raconteur.Services;

public interface ISmartSettingsService
{
    event Action? Changed;

    bool HasKey { get; }
    string Model { get; }
    string? ApiKey { get; }

    Task LoadAsync();
    Task SaveAsync(string apiKey, string model);
    Task RemoveKeyAsync();
}

/// <summary>
/// Browser-only (localStorage) settings for Smart mode.
/// The Gemini API key is never sent to Supabase or any Edge Function.
/// </summary>
public sealed partial class SmartSettingsService(IDomInterop dom) : ISmartSettingsService
{
    public const string DefaultModel = "gemini-flash-lite-latest";
    public static readonly string[] SuggestedModels =
    [
        "gemini-flash-lite-latest",
        "gemini-2.5-flash-lite",
        "gemini-flash-latest",
        "gemini-3.5-flash-lite"
    ];

    private const string KeyStorage = "raconteur.smart.key";
    private const string ModelStorage = "raconteur.smart.model";

    private bool _loaded;
    private string _apiKey = string.Empty;
    private string _model = DefaultModel;

    public event Action? Changed;

    public bool HasKey => !string.IsNullOrWhiteSpace(_apiKey);
    public string Model => string.IsNullOrWhiteSpace(_model) ? DefaultModel : _model;
    public string? ApiKey => HasKey ? _apiKey : null;

    public async Task LoadAsync()
    {
        if (_loaded) return;
        var key = await dom.GetStorageAsync(KeyStorage);
        var model = await dom.GetStorageAsync(ModelStorage);
        _apiKey = key?.Trim() ?? string.Empty;
        _model = NormalizeModel(model);
        _loaded = true;
        Changed?.Invoke();
    }

    public async Task SaveAsync(string apiKey, string model)
    {
        var cleanKey = apiKey?.Trim() ?? string.Empty;
        var cleanModel = NormalizeModel(model);
        _apiKey = cleanKey;
        _model = cleanModel;
        _loaded = true;

        if (string.IsNullOrEmpty(cleanKey))
            await dom.RemoveStorageAsync(KeyStorage);
        else
            await dom.SetStorageAsync(KeyStorage, cleanKey);

        await dom.SetStorageAsync(ModelStorage, cleanModel);
        Changed?.Invoke();
    }

    public async Task RemoveKeyAsync()
    {
        _apiKey = string.Empty;
        _loaded = true;
        await dom.RemoveStorageAsync(KeyStorage);
        Changed?.Invoke();
    }

    public static string NormalizeModel(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[7..];
        return ModelSlugRegex().IsMatch(trimmed) ? trimmed : DefaultModel;
    }

    public static bool IsValidModelSlug(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[7..];
        return ModelSlugRegex().IsMatch(trimmed);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{1,63}$")]
    private static partial Regex ModelSlugRegex();
}
