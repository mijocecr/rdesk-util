using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;

namespace RDESK_Util.Views;

public partial class LoadingDialog : Window
{
    /// <summary>
    /// Raised when the user presses Escape. LoadingService forwards it to the
    /// main window, which decides whether the current operation is cancellable.
    /// </summary>
    public event Action? CancelRequested;

    public LoadingDialog()
    {
        InitializeComponent();
    }

    public LoadingDialog(string message) : this()
    {
        SetMessage(message);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        e.Handled = true;
        CancelRequested?.Invoke();
    }

    public void SetMessage(string message)
    {
        if (MessageText != null)
            MessageText.Text = message;
    }
}
