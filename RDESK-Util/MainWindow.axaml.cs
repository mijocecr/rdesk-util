using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using RDESK_Util.Helpers;
using RDESK_Util.Services;
using RDESK_Util.Views;

namespace RDESK_Util;

public partial class MainWindow : Window
{
    private WaylanSession? _session;
    private RdeskHost? _host;
    private RdeskClient? _client;
    private ClipboardSyncService? _clipboardSync;

    private bool _sessionStarted;
    private bool _clientStarted;
    private bool _autoCapture = true;
    private bool _localPreviewActive;
    private bool _minimizedByHost;
    private bool _fullscreen;
    private bool _suppressNextKeyUp;
    private string? _connectedHost;
    private IDisposable? _connectingLoading;
    private IDisposable? _hostWaitingLoading;
    private DispatcherTimer? _networkStatusTimer;
    private bool _networkStatusRefreshing;
    private bool _captureStarting;
    private bool _stopRequestedDuringStart;

    public void DisableAutoCapture() => _autoCapture = false;

    public bool ShowPreview { get; init; } = true;
    public bool MaskSelf { get; init; } = true;
    internal bool AutoStartOnOpen { get; init; }
    internal RdeskRunMode RunMode { get; set; } = RdeskRunMode.Local;
    internal string? RemoteHost { get; set; }
    internal int ControlPort { get; set; } = RdeskProtocol.DefaultControlPort;
    internal int VideoPort { get; set; } = RdeskProtocol.DefaultVideoPort;
    internal string Token { get; set; } = "rdesk";
    internal int MaxFps { get; set; } = 24;

    private (double x, double y)? _lastPointer;
    private bool _leftDown;
    private bool _rightDown;
    private bool _middleDown;

    public MainWindow()
    {
        InitializeComponent();

        DesktopNotifier.Logger = AppendLog;

        if (!Design.IsDesignMode)
        {
            _localPreviewActive = ShowPreview;
            InitializeUi();

            // Tunnel + handledEventsToo: Alt+Enter funciona aunque un control tenga el foco.
            AddHandler(InputElement.KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel, true);
            AddHandler(InputElement.KeyUpEvent, OnGlobalKeyUp, RoutingStrategies.Tunnel, true);
            LoadingService.CancelRequested += OnLoadingCancelRequested;

            // Los modos por CLI arrancan solos; el modo local espera a la GUI.
            Opened += async (_, _) =>
            {
                if (!AutoStartOnOpen) return;

                if (RunMode == RdeskRunMode.Client)
                    await StartClientAsync();
                else if (_autoCapture)
                    StartCapture();
            };

            _networkStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _networkStatusTimer.Tick += (_, _) => RefreshNetworkStatus();
            _networkStatusTimer.Start();

            PositionChanged += (_, _) => UpdateExcludedRect();
            Resized += (_, _) => UpdateExcludedRect();
        }

        Closed += (_, _) =>
        {
            _networkStatusTimer?.Stop();
            LoadingService.CancelRequested -= OnLoadingCancelRequested;
            StopAll();
        };
    }

    // ---------- GUI ----------

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        // Read-only window: it does not probe the network or change sessions.
        await new AboutDialog().ShowDialog(this);
    }

    private void InitializeUi()
    {
        // El modo Local es solo para pruebas internas/CLI: no se muestra al usuario.
        if (RunMode == RdeskRunMode.Local)
            RunMode = RdeskRunMode.Client;

        ModeHostRadio.IsChecked = RunMode == RdeskRunMode.Host;
        ModeClientRadio.IsChecked = RunMode == RdeskRunMode.Client;
        TokenTextBox.Text = Token;
        HostIpTextBox.Text = RemoteHost ?? "";
        RefreshNetworkStatus();

        RefreshRecentList(RecentConnections.Load());
        UpdateModeUi();

        SetStatus("Ready. Select a mode and press Connect.", "Disconnected");
    }

    private void RefreshNetworkStatus()
    {
        if (_networkStatusRefreshing) return;
        _networkStatusRefreshing = true;
        _ = RefreshNetworkStatusAsync();
    }

    private async Task RefreshNetworkStatusAsync()
    {
        try
        {
            // Ping and `tailscale status` are slow: never run them on the UI thread.
            var (lan, tailscale) = await Task.Run(
                () => (NetworkStatusHelper.GetLan(), NetworkStatusHelper.GetTailscale()));

            if (Dispatcher.UIThread.CheckAccess())
                ApplyNetworkStatus(lan, tailscale);
            else
                Dispatcher.UIThread.Post(() => ApplyNetworkStatus(lan, tailscale));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NetworkStatus] Refresh failed: {ex.Message}");
        }
        finally
        {
            _networkStatusRefreshing = false;
        }
    }

    private void ApplyNetworkStatus(LanStatus lan, TailscaleStatus tailscale)
    {
        LanStatusDot.Fill = lan.Up ? RdeskOkBrush : RdeskDimBrush;
        LanInfoText.Text = lan.HostName;
        LanIpText.Text = string.IsNullOrWhiteSpace(lan.Ip) ? "--" : lan.Ip;
        ToolTip.SetTip(LanIpText,
            $"Host: {lan.HostName}\nIP: {lan.Ip}\nStatus: {(lan.Up ? "Connected" : "Disconnected")}");
        LanLatencyText.Text = lan.LatencyMs is int ms ? $"Latency: {ms} ms" : "Latency: --";

        TailscaleStatusDot.Fill = tailscale.Connected ? RdeskOkBrush : RdeskDimBrush;
        TailscaleInfoText.Text = tailscale.Installed
            ? string.IsNullOrWhiteSpace(tailscale.Ip) ? "No address" : tailscale.Ip
            : "Not installed";
        TailscaleStateText.Text = tailscale.Connected ? "Connected" : tailscale.State;
        ToolTip.SetTip(TailscaleInfoText,
            $"State: {tailscale.State}\nIP: {(string.IsNullOrWhiteSpace(tailscale.Ip) ? "--" : tailscale.Ip)}");
    }

    private void UpdateModeUi()
    {
        bool isClient = ModeClientRadio.IsChecked == true;
        bool isHost = ModeHostRadio.IsChecked == true;

        HostIpTextBox.IsEnabled = isClient;
        // El host no tiene espejo local: el atajo de pantalla completa es solo del cliente.
        FullscreenHintText.IsVisible = isClient;
        UpdateActionButton();

        FormHintText.Text = isClient
            ? "Connect to the host over TCP:47890 and receive video over UDP:47891. The token must match. Click the video to type on the remote machine."
            : isHost
                ? "The host captures and sends video but shows no local mirror: the window minimizes on start. Restore it to disconnect."
                : "Local mode captures and displays the screen without a network. Useful for testing the mirror effect and events.";
    }

    private void OnModeChanged(object? sender, RoutedEventArgs e) => UpdateModeUi();

    private void OnStartClick(object? sender, RoutedEventArgs e)
    {
        // Unico boton superior: conecta/inicia o desconecta segun el estado.
        if (_sessionStarted || _clientStarted)
        {
            StopAll();
            return;
        }

        // Un host anterior puede haber desactivado el preview; aqui se restaura.
        _localPreviewActive = ShowPreview;

        if (ModeClientRadio.IsChecked == true)
        {
            string host = HostIpTextBox.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(host))
            {
                SetStatus("Enter the host IP before connecting.", "Error", true);
                return;
            }

            RunMode = RdeskRunMode.Client;
            RemoteHost = host;
            Token = TokenTextBox.Text?.Trim() ?? "rdesk";
            StopAll();
            _ = StartClientAsync();
            return;
        }

        RunMode = ModeHostRadio.IsChecked == true ? RdeskRunMode.Host : RdeskRunMode.Client;
        RemoteHost = null;
        Token = TokenTextBox.Text?.Trim() ?? "rdesk";
        StopAll();
        StartCapture();
    }

    private void OnConnectRecentClick(object? sender, RoutedEventArgs e)
    {
        if (RecentListBox.SelectedItem is RecentConnectionView view)
            ApplyRecent(view, sender, e);
    }

    private void OnRecentDoubleTapped(object? sender, RoutedEventArgs e)
        => OnConnectRecentClick(sender, e);

    private void ApplyRecent(RecentConnectionView view, object? sender, RoutedEventArgs e)
    {
        if (view.IsActive)
        {
            StopAll();
            SetStatus($"Disconnected from {view.Host}.", "Disconnected");
            return;
        }

        HostIpTextBox.Text = view.Host;
        TokenTextBox.Text = view.Token;
        ModeClientRadio.IsChecked = true;
        UpdateModeUi();
        OnStartClick(sender, e);
    }

    private void OnRemoveRecentClick(object? sender, RoutedEventArgs e)
    {
        RecentConnectionView? view = (sender as Button)?.DataContext as RecentConnectionView
                                     ?? RecentListBox.SelectedItem as RecentConnectionView;
        if (view == null) return;

        if (view.IsActive) StopAll();
        RefreshRecentList(RecentConnections.Remove(view.Connection));
        SetStatus($"Destination {view.Host} removed.", "Disconnected");
    }

    private void RefreshRecentList(List<RecentConnection> items)
    {
        RecentListBox.Items.Clear();
        foreach (RecentConnection item in items)
        {
            bool active = !string.IsNullOrWhiteSpace(_connectedHost) &&
                          string.Equals(_connectedHost, item.Host, StringComparison.OrdinalIgnoreCase);
            RecentListBox.Items.Add(new RecentConnectionView(item, active));
        }
        RecentEmptyText.IsVisible = items.Count == 0;
    }

    private void OnStatusBarClicked(object? sender, PointerPressedEventArgs e)
        => StatusBarText.Text = "Cerratonix  |  https://github.com/mijocecr";

    private void SetStatus(string message, string? state = null, bool error = false)
    {
        StatusBarText.Text = message;
        StatusText.Text = message;
        UpdateActionButton();
        _ = state;
        _ = error;
    }

    private void UpdateActionButton()
    {
        bool active = _sessionStarted || _clientStarted;
        ActionButton.Content = active ? "Disconnect" : "Connect";
        ActionButton.Classes.Clear();
        ActionButton.Classes.Add(active ? "Danger" : "Accent");
    }

    private void FinishConnectingLoading()
    {
        _connectingLoading?.Dispose();
        _connectingLoading = null;
    }

    private static Avalonia.Media.IBrush RdeskOkBrush =>
        (Avalonia.Media.IBrush)Application.Current!.FindResource("RdeskGreen")!;

    private static Avalonia.Media.IBrush RdeskErrorBrush =>
        (Avalonia.Media.IBrush)Application.Current!.FindResource("RdeskRed")!;

    private static Avalonia.Media.IBrush RdeskDimBrush =>
        (Avalonia.Media.IBrush)Application.Current!.FindResource("RdeskTextDim")!;

    private void AppendLog(string msg)
    {
        Debug.WriteLine(msg);
        Console.WriteLine(msg);

        if (Dispatcher.UIThread.CheckAccess())
            AddLogLine(msg);
        else
            Dispatcher.UIThread.Post(() => AddLogLine(msg));
    }

    private void OnHostClientConnected(IPEndPoint endpoint)
    {
        // The host stays minimized while waiting, so only the loading dialog
        // tells the user it is still running. Keep it up until authentication.
        FinishHostWaitingLoading();
        _ = NotifyHostClientAsync(endpoint);
    }

    private void FinishHostWaitingLoading()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(FinishHostWaitingLoading);
            return;
        }

        _hostWaitingLoading?.Dispose();
        _hostWaitingLoading = null;
    }

    private void OnLoadingCancelRequested()
    {
        // Escape in the shared loading dialog. Only the minimized host-wait
        // dialog is cancellable; other operations keep their own flow.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnLoadingCancelRequested);
            return;
        }

        if (_hostWaitingLoading == null) return;

        AppendLog("[Host] Cancelled while waiting for a client.");
        StopAll(); // restores the minimized window and closes the dialog
        SetStatus("Waiting cancelled. Host stopped.", "Disconnected");
    }

    private async Task NotifyHostClientAsync(IPEndPoint endpoint)
    {
        string ip = endpoint.Address.ToString();
        string host = await ResolveHostNameAsync(endpoint.Address).ConfigureAwait(false);

        AppendLog($"[Host] Client connected: {host} ({ip})");
        DesktopNotifier.Show("Client connected", $"Host: {host}\nIP: {ip}");
    }

    private static async Task<string> ResolveHostNameAsync(IPAddress address)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var entry = await Dns.GetHostEntryAsync(address)
                .WaitAsync(cts.Token)
                .ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(entry.HostName) ? "unknown" : entry.HostName;
        }
        catch
        {
            return "unknown";
        }
    }

    private void AddLogLine(string msg)
    {
        if (LogList == null) return;
        LogList.Items.Add(msg);
        while (LogList.Items.Count > 200)
            LogList.Items.RemoveAt(0);
    }

    private void StopAll()
    {
        FinishConnectingLoading();
        FinishHostWaitingLoading();

        if (_minimizedByHost)
        {
            WindowState = WindowState.Normal;
            _minimizedByHost = false;
        }
        if (_fullscreen)
            ExitFullscreen();
        _localPreviewActive = ShowPreview;

        try { _host?.Dispose(); } catch { }
        if (_client != null)
            _client.ClipboardReceived -= OnClientClipboardReceived;
        try { _clipboardSync?.Dispose(); } catch { }
        _clipboardSync = null;
        try { _client?.Dispose(); } catch { }

        if (_captureStarting)
        {
            // The native portal negotiation owns the session right now.
            // Let StartCaptureAsync dispose it as soon as the call returns.
            _stopRequestedDuringStart = true;
        }
        else
        {
            try { _session?.Dispose(); } catch { }
            _session = null;
        }

        _host = null;
        _client = null;
        _sessionStarted = false;
        _clientStarted = false;
        _connectedHost = null;
        _lastPointer = null;
        _leftDown = _rightDown = _middleDown = false;

        ScreenView.Source = null;
        StatusText.IsVisible = true;
        Title = "rdesk-util";

        if (!Design.IsDesignMode && RecentListBox != null)
            RefreshRecentList(RecentConnections.Load());

        SetStatus("Stopped.", "Disconnected");
    }

    // ---------- Captura / red ----------

    private int EffectiveFrameWidth => RunMode == RdeskRunMode.Client
        ? (int)(_client?.RemoteWidth ?? 0)
        : (_session?.FrameWidth ?? 0);

    private int EffectiveFrameHeight => RunMode == RdeskRunMode.Client
        ? (int)(_client?.RemoteHeight ?? 0)
        : (_session?.FrameHeight ?? 0);

    private WaylanCapabilities EffectiveCapabilities => RunMode == RdeskRunMode.Client
        ? (WaylanCapabilities)(_client?.RemoteCapabilities ?? 0)
        : (WaylanCapabilities)(_session?.Capabilities ?? 0);

    private void UpdateExcludedRect()
    {
        // El host no muestra preview y su ventana está minimizada: no debe enmascarar nada.
        if (RunMode != RdeskRunMode.Local || _session == null || Design.IsDesignMode || !MaskSelf || !_localPreviewActive)
            return;

        Screen? screen = Screens.ScreenFromWindow(this);
        double scale = screen?.Scaling ?? 1.0;
        PixelRect screenBounds = screen?.Bounds ?? default;
        PixelPoint pos = Position;

        const double marginDip = 14;
        double margin = marginDip * scale;
        double x = (pos.X - screenBounds.X) - margin;
        double y = (pos.Y - screenBounds.Y) - margin;
        Size frameSize = FrameSize ?? ClientSize;
        double width = (frameSize.Width * scale) + margin * 2;
        double height = (frameSize.Height * scale) + margin * 2;

        _session.ExcludedRect = new Rect(x, y, width, height);
    }

    private (double x, double y)? ToNormalized(PointerEventArgs e)
    {
        int fw = EffectiveFrameWidth;
        int fh = EffectiveFrameHeight;
        if (fw <= 0 || fh <= 0)
            return null;

        Image view = _fullscreen ? FullscreenView : ScreenView;
        Point p = e.GetPosition(view);
        double viewW = view.Bounds.Width;
        double viewH = view.Bounds.Height;
        if (viewW <= 0 || viewH <= 0) return null;

        double scale = Math.Min(viewW / fw, viewH / fh);
        double drawnW = fw * scale;
        double drawnH = fh * scale;
        double offX = (viewW - drawnW) / 2;
        double offY = (viewH - drawnH) / 2;

        double x = (p.X - offX) / drawnW;
        double y = (p.Y - offY) / drawnH;
        return (x >= 0 && x <= 1 && y >= 0 && y <= 1) ? (x, y) : null;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        (double x, double y)? n = ToNormalized(e);
        if (n == null) return;

        WaylanCapabilities caps = EffectiveCapabilities;
        if (caps.HasFlag(WaylanCapabilities.PointerAbs))
        {
            DispatchPointerAbs(n.Value.x, n.Value.y);
        }
        else if (caps.HasFlag(WaylanCapabilities.PointerRel) && _lastPointer is { } prev)
        {
            double dx = (n.Value.x - prev.x) * EffectiveFrameWidth;
            double dy = (n.Value.y - prev.y) * EffectiveFrameHeight;
            DispatchPointerRel(dx, dy);
        }
        _lastPointer = n;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // La imagen no es un control de texto: al hacer clic debe recuperar el
        // foco para que las teclas vuelvan a enviarse al equipo remoto.
        OnScreenAreaPressed(sender, e);
        UpdateButtons(e);
    }

    private void OnScreenAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_fullscreen) FullscreenView.Focus();
        else ScreenView.Focus();
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e) => UpdateButtons(e);

    private void UpdateButtons(PointerEventArgs e)
    {
        PointerPointProperties props = e.GetCurrentPoint(_fullscreen ? FullscreenView : ScreenView).Properties;
        SendIfChanged(ref _leftDown, props.IsLeftButtonPressed, 0x110);
        SendIfChanged(ref _rightDown, props.IsRightButtonPressed, 0x111);
        SendIfChanged(ref _middleDown, props.IsMiddleButtonPressed, 0x112);
    }

    private void SendIfChanged(ref bool field, bool now, uint code)
    {
        if (field == now) return;
        field = now;
        DispatchButton(code, now);
    }

    private void OnPointerWheel(object? sender, PointerWheelEventArgs e)
        => DispatchScrollDiscrete((int)(e.Delta.X * 120), (int)(e.Delta.Y * 120));

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Los atajos se capturan en OnGlobalKeyDown (tunnel, antes del foco).
        // No reenviar teclas mientras se escribe en el formulario.
        if (e.Source is TextBox || e.Source is Button) return;
        if (!_fullscreen && MainTabs.SelectedIndex != 0) return;

        uint code = InputMap.ToEvdev(e.Key);
        if (code != 0) DispatchKey(code, true);
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (_suppressNextKeyUp)
        {
            _suppressNextKeyUp = false;
            return;
        }

        if (e.Source is TextBox || e.Source is Button) return;
        if (!_fullscreen && MainTabs.SelectedIndex != 0) return;

        uint code = InputMap.ToEvdev(e.Key);
        if (code != 0) DispatchKey(code, false);
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        // Tunnel: llega antes de que el control con el foco pueda consumir la tecla.
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            _suppressNextKeyUp = true;
            ToggleFullscreen();
            e.Handled = true;
            return;
        }

        if (_fullscreen && e.Key == Key.Escape)
        {
            _suppressNextKeyUp = true;
            ExitFullscreen();
            e.Handled = true;
        }
    }

    private void OnGlobalKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_suppressNextKeyUp) return;
        _suppressNextKeyUp = false;
        e.Handled = true;
    }

    private void DispatchPointerAbs(double normX, double normY)
    {
        if (RunMode == RdeskRunMode.Client)
        {
            _client?.SendPointerAbs(normX, normY);
        }
        else if (_session != null)
        {
            // libei espera pixeles logicos dentro de la region, no [0,1].
            _session.SendPointerAbs(
                Math.Clamp(normX, 0.0, 1.0) * EffectiveFrameWidth,
                Math.Clamp(normY, 0.0, 1.0) * EffectiveFrameHeight);
        }
    }

    private void SendInitialPointerNudge()
    {
        if (RunMode != RdeskRunMode.Client || _client == null) return;

        WaylanCapabilities caps = (WaylanCapabilities)_client.RemoteCapabilities;
        if (caps.HasFlag(WaylanCapabilities.PointerAbs))
        {
            // Dos eventos consecutive: centro y centro + 1 pixel. Así el
            // dispositivo absoluto queda inicializado sin mover el puntero
            // más que un píxel en el equipo controlado.
            double w = _client.RemoteWidth > 0 ? _client.RemoteWidth : 1920;
            double h = _client.RemoteHeight > 0 ? _client.RemoteHeight : 1080;
            _client.SendPointerAbs(0.5, 0.5);
            _client.SendPointerAbs(0.5 + 1.0 / w, 0.5 + 1.0 / h);
        }
        else if (caps.HasFlag(WaylanCapabilities.PointerRel))
        {
            _client.SendPointerRel(1, 0);
        }
        else
        {
            return;
        }

        AppendLog("[Client] Initial mouse movement sent (1 px).");
    }

    private void DispatchPointerRel(double dx, double dy)
    {
        if (RunMode == RdeskRunMode.Client)
            _client?.SendPointerRel(dx, dy);
        else
            _session?.SendPointerRel(dx, dy);
    }

    private void DispatchButton(uint code, bool pressed)
    {
        if (RunMode == RdeskRunMode.Client)
            _client?.SendButton(code, pressed);
        else
            _session?.SendButton(code, pressed);
    }

    private void DispatchScrollDiscrete(int stepX, int stepY)
    {
        if (RunMode == RdeskRunMode.Client)
            _client?.SendScrollDiscrete(stepX, stepY);
        else
            _session?.SendScrollDiscrete(stepX, stepY);
    }

    private void DispatchKey(uint code, bool pressed)
    {
        if (RunMode == RdeskRunMode.Client)
            _client?.SendKey(code, pressed);
        else
            _session?.SendKey(code, pressed);
    }

    // ---------- Pantalla completa ----------

    private void ToggleFullscreen()
    {
        if (_fullscreen)
        {
            ExitFullscreen();
            return;
        }

        _fullscreen = true;
        FullscreenView.Source = ScreenView.Source;
        FullscreenOverlay.IsVisible = true;
        WindowState = WindowState.FullScreen;
        FullscreenView.Focus();
    }

    private void ExitFullscreen()
    {
        _fullscreen = false;
        FullscreenOverlay.IsVisible = false;
        FullscreenView.Source = null;
        WindowState = WindowState.Normal;
        ScreenView.Focus();
    }

    private void SetFrame(WriteableBitmap bitmap)
    {
        // El cliente reutiliza el mismo WriteableBitmap: desasignar y volver a
        // asignar fuerza a Image a generar de nuevo su geometria de render.
        ScreenView.Source = null;
        ScreenView.Source = bitmap;
        if (_fullscreen)
        {
            FullscreenView.Source = null;
            FullscreenView.Source = bitmap;
        }
        StatusText.IsVisible = false;
        ScreenView.InvalidateVisual();
        if (_fullscreen)
            FullscreenView.InvalidateVisual();
    }

    public void StartCapture() => _ = StartCaptureAsync();

    private async Task StartCaptureAsync()
    {
        if (Design.IsDesignMode || _sessionStarted || RunMode == RdeskRunMode.Client) return;
        _sessionStarted = true;
        _captureStarting = true;
        WaylanSession? session = null;

        try
        {
            using IDisposable loading = LoadingService.Show(
                RunMode == RdeskRunMode.Host
                    ? "Starting host: negotiating capture with the portal..."
                    : "Preparing local capture...");

            // El host genera frames para la red, pero nunca muestra el espejo local.
            if (RunMode == RdeskRunMode.Host)
                _localPreviewActive = false;

            bool needFrames = _localPreviewActive || RunMode == RdeskRunMode.Host;
            session = new WaylanSession { RenderFrames = needFrames };
            _session = session;
            session.FrameRendered += bitmap =>
            {
                Dispatcher.UIThread.VerifyAccess();
                if (_localPreviewActive)
                    SetFrame(bitmap);
            };

            // waylan_core_start runs its own GLib main loop until the user
            // answers the portal permission dialog. Calling it on the UI
            // thread froze the loading dialog for the whole negotiation.
            await Task.Run(() => session!.Start());

            if (_stopRequestedDuringStart)
            {
                _stopRequestedDuringStart = false;
                FinishHostWaitingLoading();
                try { session.Dispose(); } catch { }
                if (ReferenceEquals(_session, session)) _session = null;
                _sessionStarted = false;
                return;
            }

            if (RunMode == RdeskRunMode.Host)
            {
                _host = new RdeskHost(session, ControlPort, VideoPort, Token, MaxFps);
                _host.Log += AppendLog;
                _host.ClientConnected += OnHostClientConnected;
                _host.Start();

                // Sin preview ni mascara: la ventana no debe tapar el escritorio controlado.
                session.ExcludedRect = default;
                WindowState = WindowState.Minimized;
                _minimizedByHost = true;

                // Keep a second reference open while the host is minimized: the
                // startup scope closes after 700 ms, but the user has no main
                // window to look at until a client authenticates.
                LoadingService.SetMessage(
                    $"Waiting for a client on TCP:{ControlPort}... (restore this window to disconnect)");
                _hostWaitingLoading = LoadingService.Show(
                    $"Waiting for a client on TCP:{ControlPort}... (restore this window to disconnect)",
                    this);
                SetStatus($"Host active on TCP:{ControlPort} / UDP:{VideoPort}. Window minimized: restore it to disconnect.",
                          "Host active");
            }
            else
            {
                SetStatus("Local capture active.", "Active");
            }

            MainTabs.SelectedIndex = 0;

            UpdateExcludedRect();
        }
        catch (Exception ex)
        {
            FinishHostWaitingLoading();
            // Portal denied/cancelled: do not leak the native session.
            try { session?.Dispose(); } catch { }
            if (ReferenceEquals(_session, session)) _session = null;
            _sessionStarted = false;
            AppendLog($"[RDESK-Util] Could not start capture: {ex.Message}");
            SetStatus($"Capture error: {ex.Message}", "Error", true);
        }
        finally
        {
            _captureStarting = false;
        }
    }

    public void StartClient() => _ = StartClientAsync();

    private async Task StartClientAsync()
    {
        if (Design.IsDesignMode || _clientStarted || string.IsNullOrWhiteSpace(RemoteHost))
            return;

        _clientStarted = true;
        SetStatus($"Connecting to {RemoteHost}:{ControlPort}...", "Connecting");

        try
        {
            // Keep the dialog open until the first frame, not just the handshake.
            _connectingLoading = LoadingService.Show(
                $"Connecting to {RemoteHost}:{ControlPort}...", this);
            // Give the UI loop a turn so the dialog is mapped before the await.
            await Task.Yield();

            _client = new RdeskClient(RemoteHost, ControlPort, VideoPort, Token);
            _client.Log += AppendLog;
            _client.FrameRendered += OnRemoteFrameRendered;
            await _client.ConnectAsync();
            SendInitialPointerNudge();

            if (_client.ClipboardEnabled)
            {
                _clipboardSync = new ClipboardSyncService(this, _client, AppendLog);
                _client.ClipboardReceived += OnClientClipboardReceived;
                AppendLog("[Client] Clipboard synchronization active (text, images and files).");
            }
            else
            {
                AppendLog("[Client] Clipboard synchronization unavailable on the host.");
            }

            _connectedHost = RemoteHost;
            RefreshRecentList(RecentConnections.AddOrUpdate(RemoteHost, Token));
            string waiting = $"Connected to {RemoteHost}. Waiting for video signal...";
            LoadingService.SetMessage(waiting);
            SetStatus(waiting, "Connecting");
            MainTabs.SelectedIndex = 0;

            if (App.InjectTestInput)
                _ = InjectTestInputLoopAsync();
        }
        catch (Exception ex)
        {
            FinishConnectingLoading();
            _clientStarted = false;
            AppendLog($"[Client] Error: {ex.Message}");
            SetStatus($"Connection error: {ex.Message}", "Error", true);
        }
    }

    private void OnClientClipboardReceived(RdeskClipboardSnapshot snapshot)
        => _clipboardSync?.OnRemoteClipboard(snapshot);

    private async Task InjectTestInputLoopAsync()
    {
        await Task.Delay(1000);
        while (_client is { IsDisposed: false })
        {
            _client.SendPointerAbs(0.5, 0.5);
            _client.SendButton(0x110, true);
            _client.SendButton(0x110, false);
            _client.SendKey(30, true);
            _client.SendKey(30, false);
            _client.SendScrollDiscrete(0, 120);
            AppendLog("[Client] Synthetic input sent (abs/button/key/scroll)");
            await Task.Delay(2000);
        }
    }

    private void OnRemoteFrameRendered(WriteableBitmap bitmap)
    {
        Dispatcher.UIThread.VerifyAccess();

        bool firstFrame = _connectingLoading != null;
        if (firstFrame)
        {
            FinishConnectingLoading();
            SetStatus($"Connected to {_connectedHost}. Click the screen to type.", "Connected");
        }

        SetFrame(bitmap);

        if (firstFrame && RunMode == RdeskRunMode.Client)
            ScreenView.Focus();
    }
}

// Tarjeta de conexion rapida: estado y accion segun el destino activo.
internal sealed class RecentConnectionView
{
    public RecentConnectionView(RecentConnection connection, bool isActive)
    {
        Connection = connection;
        IsActive = isActive;
    }

    public RecentConnection Connection { get; }
    public bool IsActive { get; }
    public string Host => Connection.Host;
    public string Token => Connection.Token;
    public string StatusText => IsActive
        ? "Connected now"
        : $"Last connection: {Connection.LastUsed:dd/MM HH:mm}";
    public string SummaryText => $"Token: {Token}  ·  {StatusText}";
    public string ToolTipText => $"{Host}\nToken: {Token}\n{StatusText}\nDouble-click: connect";
}
