using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace RDESK_Util.Views;

public partial class LoadingDialog : Window
{
    public LoadingDialog()
    {
        InitializeComponent();
    }

    public LoadingDialog(string message) : this()
    {
        SetMessage(message);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    public void SetMessage(string message)
    {
        if (MessageText != null)
            MessageText.Text = message;
    }
}
