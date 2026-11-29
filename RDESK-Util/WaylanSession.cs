namespace RDESK_Util;

using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;



public sealed unsafe class WaylanSession : IDisposable
{
    private readonly object _lock = new();
    private IntPtr _core;
    private WaylanFrameCallback? _callbackPin;
    private byte[] _staging = Array.Empty<byte>();
    private int _width;
    private int _height;
    private int _stride;
    private bool _hasFrame;
    private bool _renderQueued;
    private WriteableBitmap? _bitmap;
    private bool _disposed;

    public event Action<WriteableBitmap>? FrameRendered;

    // En modo self-test no hay ventana ni UI: solo contamos frames.
    public bool RenderFrames { get; set; } = true;
    public long FrameCount { get; private set; }
    public int FrameWidth { get; private set; }
    public int FrameHeight { get; private set; }

    public string LastError => _core == IntPtr.Zero ? "(no session)" : WaylanNative.GetLastError(_core);

    // Rectangulo en pixeles del frame capturado que corresponde a nuestra propia ventana.
    // Se pinta negro para evitar el efecto espejo (ventana dentro de ventana).
    public Rect ExcludedRect { get; set; }

    public WaylanSession()
    {
        _core = WaylanNative.waylan_core_create();
        if (_core == IntPtr.Zero)
            throw new InvalidOperationException("waylan_core_create returned a null pointer.");

        _callbackPin = OnFrame;
        WaylanStatus st = WaylanNative.waylan_core_set_frame_callback(_core, _callbackPin, IntPtr.Zero);
        if (st != WaylanStatus.Ok)
            throw new InvalidOperationException($"Error registering callback ({st}): {WaylanNative.GetLastError(_core)}");
    }

    public uint Capabilities => _core == IntPtr.Zero ? 0 : WaylanNative.waylan_core_get_capabilities(_core);

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        WaylanStatus st = WaylanNative.waylan_core_start(_core);
        if (st != WaylanStatus.Ok)
            throw new InvalidOperationException($"waylan_core_start failed ({st}): {WaylanNative.GetLastError(_core)}");
    }

    public void Stop()
    {
        if (_core != IntPtr.Zero)
            WaylanNative.waylan_core_stop(_core);
    }

    private void OnFrame(byte* bgraData, uint width, uint height, int stride, long ptsNs, IntPtr userData)
    {
        _ = ptsNs;
        _ = userData;

        if (_disposed || bgraData == null || width == 0 || height == 0 || stride <= 0)
            return;

        int w = (int)width;
        int h = (int)height;
        int totalBytes = checked(stride * h);

        lock (_lock)
        {
            if (_staging.Length < totalBytes)
                _staging = new byte[totalBytes];

            Marshal.Copy((IntPtr)bgraData, _staging, 0, totalBytes);
            _width = w;
            _height = h;
            _stride = stride;
            FrameWidth = w;
            FrameHeight = h;
            _hasFrame = true;
            FrameCount++;

            if (RenderFrames && !_renderQueued)
            {
                _renderQueued = true;
                Dispatcher.UIThread.Post(RenderFrameOnUi, DispatcherPriority.Render);
            }
        }
    }

    private void RenderFrameOnUi()
    {
        byte[] buffer;
        int w, h, stride;

        lock (_lock)
        {
            _renderQueued = false;
            if (_disposed || !_hasFrame)
                return;

            buffer = _staging;
            w = _width;
            h = _height;
            stride = _stride;
            _hasFrame = false;
        }

        // Romper el efecto espejo: la captura incluye nuestra propia ventana, que a su vez
        // muestra la captura. Pintamos esa zona del frame antes de subirlo al bitmap.
        Rect excluded = ExcludedRect;
        if (excluded.Width > 0 && excluded.Height > 0)
        {
            int x0 = Math.Clamp((int)Math.Floor(excluded.X), 0, w);
            int y0 = Math.Clamp((int)Math.Floor(excluded.Y), 0, h);
            int x1 = Math.Clamp((int)Math.Ceiling(excluded.Right), 0, w);
            int y1 = Math.Clamp((int)Math.Ceiling(excluded.Bottom), 0, h);

            if (x1 > x0 && y1 > y0 && stride >= w * 4)
            {
                for (int y = y0; y < y1; y++)
                {
                    int offset = (y * stride) + (x0 * 4);
                    int length = (x1 - x0) * 4;
                    if (offset >= 0 && offset + length <= buffer.Length)
                        Array.Clear(buffer, offset, length);
                }
            }
        }

        if (_bitmap == null || _bitmap.PixelSize.Width != w || _bitmap.PixelSize.Height != h)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(
                new PixelSize(w, h),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
        }

        using (ILockedFramebuffer fb = _bitmap.Lock())
        {
            int rowBytesToCopy = Math.Min(stride, fb.RowBytes);
            fixed (byte* src = buffer)
            {
                for (int y = 0; y < h; y++)
                {
                    Buffer.MemoryCopy(
                        src + (y * stride),
                        (byte*)fb.Address + (y * fb.RowBytes),
                        fb.RowBytes,
                        rowBytesToCopy);
                }
            }
        }

        FrameRendered?.Invoke(_bitmap);
    }

    public WaylanStatus SendPointerAbs(double x, double y)
        => (_disposed || _core == IntPtr.Zero)
            ? WaylanStatus.NotStarted
            : WaylanNative.waylan_core_send_pointer_motion_abs(_core, x, y);

    public WaylanStatus SendPointerRel(double dx, double dy)
        => (_disposed || _core == IntPtr.Zero)
            ? WaylanStatus.NotStarted
            : WaylanNative.waylan_core_send_pointer_motion_rel(_core, dx, dy);

    public WaylanStatus SendButton(uint buttonCode, bool pressed)
        => (_disposed || _core == IntPtr.Zero)
            ? WaylanStatus.NotStarted
            : WaylanNative.waylan_core_send_pointer_button(_core, buttonCode, pressed);

    public WaylanStatus SendScrollDiscrete(int stepX, int stepY)
        => (_disposed || _core == IntPtr.Zero)
            ? WaylanStatus.NotStarted
            : WaylanNative.waylan_core_send_pointer_scroll_discrete(_core, stepX, stepY);

    public WaylanStatus SendKey(uint keyCode, bool pressed)
        => (_disposed || _core == IntPtr.Zero)
            ? WaylanStatus.NotStarted
            : WaylanNative.waylan_core_send_key(_core, keyCode, pressed);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_core != IntPtr.Zero)
        {
            WaylanNative.waylan_core_stop(_core);
            WaylanNative.waylan_core_set_frame_callback(_core, null, IntPtr.Zero);
            WaylanNative.waylan_core_destroy(_core);
            _core = IntPtr.Zero;
        }

        lock (_lock)
        {
            _bitmap?.Dispose();
            _bitmap = null;
            _staging = Array.Empty<byte>();
        }

        _callbackPin = null;
    }
}