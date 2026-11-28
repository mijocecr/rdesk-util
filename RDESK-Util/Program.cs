using Avalonia;
using System;
using System.Threading;

namespace RDESK_Util;

internal enum RdeskRunMode
{
    Local,
    Host,
    Client
}

class Program
{
    private const string SingleInstanceName = "RDESK-Util-SingleInstance";
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        if (Array.IndexOf(args, "--self-test") >= 0)
        {
            Environment.ExitCode = SelfTest.Run();
            return;
        }

        ParseArgs(args);

        // El modo local es una sola ventana; host y client deben poder convivir
        // en la misma máquina para probar el protocolo.
        if (App.Mode == RdeskRunMode.Local && !AcquireSingleInstance())
            return;

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    private static void ParseArgs(string[] args)
    {
        App.AutoCapture = Array.IndexOf(args, "--no-capture") < 0;
        App.ShowLocalPreview = Array.IndexOf(args, "--no-preview") < 0;
        App.MaskSelfWindow = Array.IndexOf(args, "--no-mask") < 0;
        App.InjectTestInput = Array.IndexOf(args, "--inject-input") >= 0;

        string? connectIp = GetOptionValue(args, "--connect");
        bool isHost = Array.IndexOf(args, "--host") >= 0;

        int controlPort = int.TryParse(GetOptionValue(args, "--control-port"), out int cp) && cp > 0
            ? cp
            : RdeskProtocol.DefaultControlPort;

        int videoPort = int.TryParse(GetOptionValue(args, "--video-port"), out int vp) && vp > 0
            ? vp
            : RdeskProtocol.DefaultVideoPort;

        App.ControlPort = controlPort;
        App.VideoPort = videoPort;
        // Token compartido y tope de fps (solo afecta al host).
        App.Token = GetOptionValue(args, "--token") ?? "rdesk";
        App.MaxFps = int.TryParse(GetOptionValue(args, "--fps"), out int fps)
            ? Math.Clamp(fps, 1, 60)
            : 24;

        if (!string.IsNullOrWhiteSpace(connectIp))
        {
            App.Mode = RdeskRunMode.Client;
            App.RemoteHost = connectIp;
            App.AutoCapture = false;
            if (Array.IndexOf(args, "--no-preview") < 0)
                App.ShowLocalPreview = true;
        }
        else if (isHost)
        {
            App.Mode = RdeskRunMode.Host;
        }
        else
        {
            App.Mode = RdeskRunMode.Local;
        }
    }

    private static string? GetOptionValue(string[] args, string flag)
    {
        int idx = Array.IndexOf(args, flag);
        return (idx >= 0 && idx + 1 < args.Length) ? args[idx + 1] : null;
    }

    private static bool AcquireSingleInstance()
    {
        try
        {
            _singleInstanceMutex = new Mutex(true, SingleInstanceName, out bool createdNew);
            return createdNew;
        }
        catch (AbandonedMutexException ex)
        {
            _singleInstanceMutex = ex.Mutex;
            return true;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}