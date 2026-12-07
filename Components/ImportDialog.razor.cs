using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Raconteur.Helpers;
using Raconteur.Models;
using Raconteur.Services;

namespace Raconteur.Components;

public partial class ImportDialog
{
    private enum ImportStep { Input, Loading, Preview }

    private ImportStep _step = ImportStep.Input;
    private string _url = string.Empty;
    private string? _error;
    private bool _canRetry;
    private FeedPreview? _feed;
    private ElementReference _input;
    private ElementReference _confirm;
    private bool _focusInput = true;
    private bool _focusConfirm;

    [Inject] private IFeedService Feeds { get; set; } = default!;

    [Parameter] public string InitialUrl { get; set; } = string.Empty;
    /// <summary>Names of existing channels, used to reject duplicates.</summary>
    [Parameter] public IEnumerable<string> ExistingNames { get; set; } = Array.Empty<string>();
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter] public EventCallback<FeedPreview> OnConfirm { get; set; }

    protected override void OnInitialized() => _url = InitialUrl;

    private void OnInput(ChangeEventArgs e)
    {
        _url = e.Value?.ToString() ?? string.Empty;
        _error = null;
    }

    private async Task CheckAsync()
    {
        if (_step == ImportStep.Loading) return;

        _error = FeedUrlValidator.Validate(_url, ExistingNames);
        _canRetry = false;
        if (_error is not null) return;

        _step = ImportStep.Loading;
        StateHasChanged();
        try
        {
            _feed = await Feeds.PreviewAsync(_url.Trim());
            _step = ImportStep.Preview;
            _focusConfirm = true;
        }
        catch (FeedException ex)
        {
            _error = ex.Message;
            _canRetry = true;
            _step = ImportStep.Input;
            _focusInput = true;
        }
        catch (Exception)
        {
            // Never show raw exceptions to the user.
            _error = "Couldn't load this feed. Check the URL and try again.";
            _canRetry = true;
            _step = ImportStep.Input;
            _focusInput = true;
        }
    }

    private async Task RetryOrClearAsync()
    {
        if (_canRetry) { await CheckAsync(); return; }
        _url = string.Empty;
        _error = null;
        _focusInput = true;
    }

    private void BackToInput()
    {
        _step = ImportStep.Input;
        _focusInput = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusInput && _step == ImportStep.Input)
        {
            _focusInput = false;
            await _input.FocusAsync();
        }
        else if (_focusConfirm && _step == ImportStep.Preview)
        {
            _focusConfirm = false;
            await _confirm.FocusAsync();
        }
    }
}
