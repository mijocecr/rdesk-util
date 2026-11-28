using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace RDESK_Util;

public partial class App : Application
{
    public static bool AutoCapture { get; set; } = true;
    public static bool ShowLocalPreview { get; set; } = true;
    public static bool MaskSelfWindow { get; set; } = true;
    public static bool InjectTestInput { get; set; }

    internal static RdeskRunMode Mode { get; set; } = RdeskRunMode.Local;
    internal static string? RemoteHost { get; set; }
    internal static int ControlPort { get; set; } = RdeskProtocol.DefaultControlPort;
    internal static int VideoPort { get; set; } = RdeskProtocol.DefaultVideoPort;
    internal static string Token { get; set; } = "rdesk";
    internal static int MaxFps { get; set; } = 24;

    private MainWindow? _backgroundWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (!Design.IsDesignMode &&
            ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = new MainWindow
            {
                ShowPreview = ShowLocalPreview,
                MaskSelf = MaskSelfWindow,
                RunMode = Mode,
                RemoteHost = RemoteHost,
                ControlPort = ControlPort,
                VideoPort = VideoPort,
                Token = Token,
                MaxFps = MaxFps,
                AutoStartOnOpen = Mode != RdeskRunMode.Local
            };

            if (!AutoCapture)
                mainWindow.DisableAutoCapture();

            if (ShowLocalPreview)
            {
                desktop.MainWindow = mainWindow;
            }
            else
            {
                _backgroundWindow = mainWindow;
                if (Mode == RdeskRunMode.Client)
                    mainWindow.StartClient();
                else if (AutoCapture)
                    mainWindow.StartCapture();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}