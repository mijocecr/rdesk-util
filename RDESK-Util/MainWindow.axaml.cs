using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using RDESK_Util.Services;

namespace RDESK_Util;

public partial class MainWindow : Window
{
    private WaylanSession? _session;
    private RdeskHost? _host;
    private RdeskClient? _client;

    private bool _sessionStarted;
    private bool _clientStarted;
    private bool _autoCapture = true;
    private bool _localPreviewActive;
    private bool _minimizedByHost;
    private bool _fullscreen;
    private bool _suppressNextKeyUp;
    private string? _connectedHost;
    private IDisposable? _connectingLoading;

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

        if (!Design.IsDesignMode)
        {
            _localPreviewActive = ShowPreview;
            InitializeUi();

            // Tunnel + handledEventsToo: Alt+Enter funciona aunque un control tenga el foco.
            AddHandler(InputElement.KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel, true);
            AddHandler(InputElement.KeyUpEvent, OnGlobalKeyUp, RoutingStrategies.Tunnel, true);

            // Los modos por CLI arrancan solos; el modo local espera a la GUI.
            Opened += async (_, _) =>
            {
                if (!AutoStartOnOpen) return;

                if (RunMode == RdeskRunMode.Client)
                    await StartClientAsync();
                else if (_autoCapture)
                    StartCapture();
            };

            PositionChanged += (_, _) => UpdateExcludedRect();
            Resized += (_, _) => UpdateExcludedRect();
        }

        Closed += (_, _) => StopAll();
    }

    // ---------- GUI ----------

    private void InitializeUi()
    {
        // El modo Local es solo para pruebas internas/CLI: no se muestra al usuario.
        if (RunMode == RdeskRunMode.Local)
            RunMode = RdeskRunMode.Client;

        ModeHostRadio.IsChecked = RunMode == RdeskRunMode.Host;
        ModeClientRadio.IsChecked = RunMode == RdeskRunMode.Client;
        TokenTextBox.Text = Token;
        HostIpTextBox.Text = RemoteHost ?? "";
        UpdateLocalMachineLabel();

        RefreshRecentList(RecentConnections.Load());
        UpdateModeUi();

        SetStatus("Listo. Selecciona un modo y pulsa Iniciar.", "Sin conexión");
    }

    private void UpdateLocalMachineLabel()
    {
        string name = GetLocalHostName();
        string ip = GetLocalIPv4();
        LocalMachineText.Text = string.IsNullOrWhiteSpace(ip) ? name : $"{name}\n{ip}";
    }

    private static string GetLocalHostName()
    {
        try { return Dns.GetHostName(); }
        catch { return Environment.MachineName; }
    }

    private static string GetLocalIPv4()
    {
        // Connect() en UDP solo elige la ruta: no envia ningun paquete.
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 65535));
            if (socket.LocalEndPoint is IPEndPoint ep && ep.Address != IPAddress.Any)
                return ep.Address.ToString();
        }
        catch { }

        try
        {
            foreach (IPAddress address in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address))
                    return address.ToString();
            }
        }
        catch { }

        return "127.0.0.1";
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
            ? "Conecta al host por TCP:47890 y recibe el vídeo por UDP:47891. El token debe coincidir. Haz clic en el vídeo para escribir en el equipo remoto."
            : isHost
                ? "El host captura y envía vídeo, pero no muestra el espejo local: la ventana se minimiza al iniciar. Restáurala para desconectar."
                : "El modo local captura y muestra la pantalla sin red. Útil para probar el efecto espejo y los eventos.";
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
                SetStatus("Escribe la IP del host antes de conectar.", "Error", true);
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
            SetStatus($"Desconectado de {view.Host}.", "Sin conexión");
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
        SetStatus($"Destino {view.Host} eliminado.", "Sin conexión");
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
        ActionButton.Content = active ? "Desconectar" : "Conectar";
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

        if (_minimizedByHost)
        {
            WindowState = WindowState.Normal;
            _minimizedByHost = false;
        }
        if (_fullscreen)
            ExitFullscreen();
        _localPreviewActive = ShowPreview;

        try { _host?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        try { _session?.Dispose(); } catch { }

        _host = null;
        _client = null;
        _session = null;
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

        SetStatus("Detenido.", "Sin conexión");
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

        AppendLog("[Client] Movimiento inicial de ratón enviado (1 px).");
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

    public void StartCapture()
    {
        if (Design.IsDesignMode || _sessionStarted || RunMode == RdeskRunMode.Client) return;
        _sessionStarted = true;

        using IDisposable loading = LoadingService.Show(
            RunMode == RdeskRunMode.Host
                ? "Iniciando host: negociando captura con el portal..."
                : "Preparando captura local...");

        try
        {
            // El host genera frames para la red, pero nunca muestra el espejo local.
            if (RunMode == RdeskRunMode.Host)
                _localPreviewActive = false;

            bool needFrames = _localPreviewActive || RunMode == RdeskRunMode.Host;
            _session = new WaylanSession { RenderFrames = needFrames };
            _session.FrameRendered += bitmap =>
            {
                Dispatcher.UIThread.VerifyAccess();
                if (_localPreviewActive)
                    SetFrame(bitmap);
            };
            _session.Start();

            if (RunMode == RdeskRunMode.Host)
            {
                _host = new RdeskHost(_session, ControlPort, VideoPort, Token, MaxFps);
                _host.Log += AppendLog;
                _host.Start();

                // Sin preview ni mascara: la ventana no debe tapar el escritorio controlado.
                _session.ExcludedRect = default;
                WindowState = WindowState.Minimized;
                _minimizedByHost = true;
                SetStatus($"Host activo en TCP:{ControlPort} / UDP:{VideoPort}. Ventana minimizada: restáurala para desconectar.",
                          "Host activo");
            }
            else
            {
                SetStatus("Captura local activa.", "Activo");
            }

            MainTabs.SelectedIndex = 0;

            UpdateExcludedRect();
        }
        catch (Exception ex)
        {
            _sessionStarted = false;
            AppendLog($"[RDESK-Util] No se pudo iniciar la captura: {ex.Message}");
            SetStatus($"Error de captura: {ex.Message}", "Error", true);
        }
    }

    public void StartClient() => _ = StartClientAsync();

    private async Task StartClientAsync()
    {
        if (Design.IsDesignMode || _clientStarted || string.IsNullOrWhiteSpace(RemoteHost))
            return;

        _clientStarted = true;
        SetStatus($"Conectando a {RemoteHost}:{ControlPort}...", "Conectando");

        // Se mantiene abierto hasta que llegue el primer frame, no solo hasta el handshake.
        _connectingLoading = LoadingService.Show($"Conectando a {RemoteHost}:{ControlPort}...", this);
        //dar un turno al bucle de UI para que el dialogo se mapee antes del await
        await Task.Yield();

        try
        {
            _client = new RdeskClient(RemoteHost, ControlPort, VideoPort, Token);
            _client.Log += AppendLog;
            _client.FrameRendered += OnRemoteFrameRendered;
            await _client.ConnectAsync();
            SendInitialPointerNudge();

            _connectedHost = RemoteHost;
            RefreshRecentList(RecentConnections.AddOrUpdate(RemoteHost, Token));
            LoadingService.SetMessage($"Conectado a {RemoteHost}. Esperando señal de vídeo...");
            SetStatus($"Conectado a {RemoteHost}. Esperando señal de vídeo...", "Conectando");
            MainTabs.SelectedIndex = 0;

            if (App.InjectTestInput)
                _ = InjectTestInputLoopAsync();
        }
        catch (Exception ex)
        {
            FinishConnectingLoading();
            _clientStarted = false;
            AppendLog($"[Client] Error: {ex.Message}");
            SetStatus($"Error de conexión: {ex.Message}", "Error", true);
        }
    }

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
            AppendLog("[Client] Input sintético enviado (abs/button/key/scroll)");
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
            SetStatus($"Conectado a {_connectedHost}. Haz clic en la pantalla para escribir.", "Conectado");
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
        ? "Conectado ahora"
        : $"Última conexión: {Connection.LastUsed:dd/MM HH:mm}";
    public string SummaryText => $"Token: {Token}  ·  {StatusText}";
    public string ToolTipText => $"{Host}\nToken: {Token}\n{StatusText}\nDoble clic: conectar";
}
