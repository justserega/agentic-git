using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Agit.ViewModels;

public sealed record ConfirmActionOutcome(bool Success, string? Error = null, bool SuggestForce = false);

public sealed partial class ConfirmActionViewModel : ViewModelBase
{
    private readonly Func<bool, Task<ConfirmActionOutcome>>? _executeAsync;
    private readonly Func<bool, bool, Task<ConfirmActionOutcome>>? _executeWithSecondaryAsync;
    private readonly string _confirmButtonText;
    private readonly Func<bool, string>? _confirmButtonTextFactory;
    private readonly Func<bool, bool, string>? _confirmButtonTextFactory2;
    private readonly string? _commandPreview;
    private readonly Func<bool, string>? _commandPreviewFactory;
    private readonly Func<bool, bool, string>? _commandPreviewFactory2;

    public string Title { get; }
    public string Message { get; }
    public string? Detail { get; }
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
    public bool DetailIsMonospace { get; }
    public string? CheckboxLabel { get; }
    public bool HasCheckbox => !string.IsNullOrWhiteSpace(CheckboxLabel);
    public string? SecondaryCheckboxLabel { get; }
    public bool HasSecondaryCheckbox => !string.IsNullOrWhiteSpace(SecondaryCheckboxLabel);
    public string ConfirmButtonText => _confirmButtonTextFactory2?.Invoke(IsCheckboxChecked, IsSecondaryCheckboxChecked)
        ?? _confirmButtonTextFactory?.Invoke(IsCheckboxChecked)
        ?? _confirmButtonText;
    public string? CommandPreview => _commandPreviewFactory2?.Invoke(IsCheckboxChecked, IsSecondaryCheckboxChecked)
        ?? _commandPreviewFactory?.Invoke(IsCheckboxChecked)
        ?? _commandPreview;
    public bool HasCommandPreview => !string.IsNullOrWhiteSpace(CommandPreview);
    public bool IsDestructive { get; }
    public bool ShowCancelButton { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmButtonText))]
    [NotifyPropertyChangedFor(nameof(CommandPreview))]
    [NotifyPropertyChangedFor(nameof(HasCommandPreview))]
    private bool _isCheckboxChecked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmButtonText))]
    [NotifyPropertyChangedFor(nameof(CommandPreview))]
    [NotifyPropertyChangedFor(nameof(HasCommandPreview))]
    private bool _isSecondaryCheckboxChecked;

    [ObservableProperty]
    private bool _isSubmitting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public Action<bool>? CloseRequested { get; set; }

    public ConfirmActionViewModel(
        string title,
        string message,
        string? detail = null,
        bool detailIsMonospace = false,
        string? checkboxLabel = null,
        bool initialCheckboxChecked = false,
        string confirmButtonText = "OK",
        bool isDestructive = false,
        bool showCancelButton = true,
        Func<bool, Task<ConfirmActionOutcome>>? executeAsync = null,
        Func<bool, string>? confirmButtonTextFactory = null,
        string? commandPreview = null,
        Func<bool, string>? commandPreviewFactory = null,
        string? secondaryCheckboxLabel = null,
        bool initialSecondaryCheckboxChecked = false,
        Func<bool, bool, Task<ConfirmActionOutcome>>? executeWithSecondaryAsync = null,
        Func<bool, bool, string>? confirmButtonTextFactory2 = null,
        Func<bool, bool, string>? commandPreviewFactory2 = null)
    {
        Title = title;
        Message = message;
        Detail = detail;
        DetailIsMonospace = detailIsMonospace;
        CheckboxLabel = checkboxLabel;
        _isCheckboxChecked = initialCheckboxChecked;
        SecondaryCheckboxLabel = secondaryCheckboxLabel;
        _isSecondaryCheckboxChecked = initialSecondaryCheckboxChecked;
        _confirmButtonText = confirmButtonText;
        _confirmButtonTextFactory = confirmButtonTextFactory;
        _confirmButtonTextFactory2 = confirmButtonTextFactory2;
        _commandPreview = commandPreview;
        _commandPreviewFactory = commandPreviewFactory;
        _commandPreviewFactory2 = commandPreviewFactory2;
        IsDestructive = isDestructive;
        ShowCancelButton = showCancelButton;
        _executeAsync = executeAsync;
        _executeWithSecondaryAsync = executeWithSecondaryAsync;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (IsSubmitting)
        {
            return;
        }

        if (_executeWithSecondaryAsync is null && _executeAsync is null)
        {
            CloseRequested?.Invoke(true);
            return;
        }

        ErrorMessage = null;
        IsSubmitting = true;
        try
        {
            var outcome = _executeWithSecondaryAsync is not null
                ? await _executeWithSecondaryAsync(IsCheckboxChecked, IsSecondaryCheckboxChecked)
                : await _executeAsync!(IsCheckboxChecked);
            if (outcome.Success)
            {
                CloseRequested?.Invoke(true);
                return;
            }

            ErrorMessage = string.IsNullOrWhiteSpace(outcome.Error)
                ? "Operation failed."
                : outcome.Error;

            if (outcome.SuggestForce && HasCheckbox && !IsCheckboxChecked)
            {
                IsCheckboxChecked = true;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsSubmitting)
        {
            return;
        }

        CloseRequested?.Invoke(false);
    }
}
