using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Agit.ViewModels;

public sealed record ConfirmActionOutcome(bool Success, string? Error = null, bool SuggestForce = false);

public sealed partial class ConfirmActionViewModel : ViewModelBase
{
    private readonly Func<bool, Task<ConfirmActionOutcome>>? _executeAsync;

    public string Title { get; }
    public string Message { get; }
    public string? Detail { get; }
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
    public bool DetailIsMonospace { get; }
    public string? CheckboxLabel { get; }
    public bool HasCheckbox => !string.IsNullOrWhiteSpace(CheckboxLabel);
    public string ConfirmButtonText { get; }
    public bool IsDestructive { get; }
    public bool ShowCancelButton { get; }

    [ObservableProperty]
    private bool _isCheckboxChecked;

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
        Func<bool, Task<ConfirmActionOutcome>>? executeAsync = null)
    {
        Title = title;
        Message = message;
        Detail = detail;
        DetailIsMonospace = detailIsMonospace;
        CheckboxLabel = checkboxLabel;
        _isCheckboxChecked = initialCheckboxChecked;
        ConfirmButtonText = confirmButtonText;
        IsDestructive = isDestructive;
        ShowCancelButton = showCancelButton;
        _executeAsync = executeAsync;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (IsSubmitting)
        {
            return;
        }

        if (_executeAsync is null)
        {
            CloseRequested?.Invoke(true);
            return;
        }

        ErrorMessage = null;
        IsSubmitting = true;
        try
        {
            var outcome = await _executeAsync(IsCheckboxChecked);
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
