namespace RDESK_Util;

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using RDESK_Util.Helpers;



public sealed unsafe class WaylanSession : IDisposable
{
    private readonly object _lock = new();
    private IntPtr _core;
    private WaylanFrameCallback? _callbackPin;
    private WaylanClipboardOwnerChangedCallback? _clipboardOwnerCallbackPin;
    private WaylanClipboardTransferCallback? _clipboardTransferCallbackPin;
    private byte[] _staging = Array.Empty<byte>();
    private int _width;
    private int _height;
    private int _stride;
    private bool _hasFrame;
    private bool _renderQueued;
    private WriteableBitmap? _bitmap;
    private bool _disposed;

    public event Action<WriteableBitmap>? FrameRendered;

    // Raised on native/portal threads: subscribers must marshal to their own context.
    public event Action<string[], bool>? ClipboardOwnerChanged;
    public event Action<string, uint>? ClipboardTransferRequested;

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

        _clipboardOwnerCallbackPin = OnClipboardOwnerChanged;
        _clipboardTransferCallbackPin = OnClipboardTransfer;
        WaylanNative.waylan_core_set_clipboard_callbacks(
            _core, _clipboardOwnerCallbackPin, _clipboardTransferCallbackPin, IntPtr.Zero);
    }

    public uint Capabilities => _core == IntPtr.Zero ? 0 : WaylanNative.waylan_core_get_capabilities(_core);

    public bool ClipboardSupported =>
        (Capabilities & (uint)WaylanCapabilities.Clipboard) != 0 ||
        (_core != IntPtr.Zero && WaylanNative.waylan_core_get_clipboard_capabilities(_core) != 0);

    private void OnClipboardOwnerChanged(IntPtr mimeTypes, nuint mimeCount, bool sessionIsOwner, IntPtr userData)
    {
        _ = userData;
        if (_disposed) return;

        var mimes = new List<string>();
        int count = mimeCount > int.MaxValue ? int.MaxValue : (int)mimeCount;
        for (int i = 0; i < count; i++)
        {
            IntPtr ptr = Marshal.ReadIntPtr(mimeTypes, i * IntPtr.Size);
            string? mime = Marshal.PtrToStringUTF8(ptr);
            if (!string.IsNullOrEmpty(mime))
                mimes.Add(mime);
        }
        ClipboardOwnerChanged?.Invoke(mimes.ToArray(), sessionIsOwner);
    }

    private void OnClipboardTransfer(IntPtr mimeType, uint serial, IntPtr userData)
    {
        _ = userData;
        if (_disposed) return;

        string? mime = Marshal.PtrToStringUTF8(mimeType);
        if (!string.IsNullOrEmpty(mime))
            ClipboardTransferRequested?.Invoke(mime, serial);
    }

    public byte[]? ReadClipboard(string mimeType)
    {
        if (_disposed || _core == IntPtr.Zero || string.IsNullOrWhiteSpace(mimeType)) return null;

        WaylanStatus st = WaylanNative.waylan_core_read_selection(_core, mimeType, out IntPtr data, out nuint len);
        if (st != WaylanStatus.Ok || data == IntPtr.Zero || len == 0 || len > int.MaxValue)
        {
            if (data != IntPtr.Zero) WaylanNative.waylan_core_free(data);
            return null;
        }

        byte[] result = new byte[(int)len];
        Marshal.Copy(data, result, 0, result.Length);
        WaylanNative.waylan_core_free(data);
        return result;
    }

    public void AnswerClipboardTransfer(uint serial, byte[]? data)
    {
        if (_disposed || _core == IntPtr.Zero) return;

        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (data is { Length: > 0 })
            {
                ptr = Marshal.AllocHGlobal(data.Length);
                Marshal.Copy(data, 0, ptr, data.Length);
            }
            WaylanStatus st = WaylanNative.waylan_core_answer_selection(_core, serial, ptr, (nuint)(data?.Length ?? 0));
            if (st != WaylanStatus.Ok)
                AnswerError = $"Clipboard transfer {serial} failed ({st}): {LastError}";
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeHGlobal(ptr);
        }
    }

    public void SetClipboardSelection(IReadOnlyList<string> mimeTypes)
    {
        if (_disposed || _core == IntPtr.Zero || mimeTypes.Count == 0) return;
        _ = AllocateUtf8Array(mimeTypes, out IntPtr array);
        try
        {
            WaylanNative.waylan_core_set_selection(_core, array, (nuint)mimeTypes.Count);
        }
        finally
        {
            FreeUtf8Array(array, mimeTypes.Count);
        }
    }

    public string? StartFileTransfer(IReadOnlyList<string> paths)
    {
        if (_disposed || _core == IntPtr.Zero || paths.Count == 0) return null;
        _ = AllocateUtf8Array(paths, out IntPtr array);
        try
        {
            WaylanStatus st = WaylanNative.waylan_core_start_file_transfer(
                _core, array, (nuint)paths.Count, out IntPtr keyPtr);
            if (st != WaylanStatus.Ok || keyPtr == IntPtr.Zero) return null;

            string key = Marshal.PtrToStringUTF8(keyPtr) ?? string.Empty;
            WaylanNative.waylan_core_free(keyPtr);
            return string.IsNullOrEmpty(key) ? null : key;
        }
        finally
        {
            FreeUtf8Array(array, paths.Count);
        }
    }

    public string[]? RetrieveFiles(string key)
    {
        if (_disposed || _core == IntPtr.Zero || string.IsNullOrWhiteSpace(key)) return null;

        WaylanStatus st = WaylanNative.waylan_core_retrieve_files(_core, key, out IntPtr paths, out nuint count);
        if (st != WaylanStatus.Ok || paths == IntPtr.Zero || count == 0 || count > 256) return null;

        var result = new List<string>();
        int n = (int)count;
        for (int i = 0; i < n; i++)
        {
            IntPtr ptr = Marshal.ReadIntPtr(paths, i * IntPtr.Size);
            string? path = Marshal.PtrToStringUTF8(ptr);
            if (!string.IsNullOrEmpty(path))
                result.Add(path);
        }
        WaylanNative.waylan_core_free_strings(paths, count);
        return result.ToArray();
    }

    internal string? AnswerError { get; private set; }

    private static IntPtr AllocateUtf8Array(IReadOnlyList<string> values, out IntPtr array)
    {
        array = Marshal.AllocHGlobal(IntPtr.Size * Math.Max(1, values.Count));
        for (int i = 0; i < values.Count; i++)
            Marshal.WriteIntPtr(array, i * IntPtr.Size, Marshal.StringToCoTaskMemUTF8(values[i]));
        return array;
    }

    private static void FreeUtf8Array(IntPtr array, int count)
    {
        if (array == IntPtr.Zero) return;
        for (int i = 0; i < count; i++)
        {
            IntPtr item = Marshal.ReadIntPtr(array, i * IntPtr.Size);
            if (item != IntPtr.Zero) Marshal.FreeCoTaskMem(item);
        }
        Marshal.FreeHGlobal(array);
    }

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

        // The Avalonia bitmap is UI-affine and cheap to release: do it here,
        // on the caller (UI) thread. The native shutdown is the expensive part.
        lock (_lock)
        {
            _bitmap?.Dispose();
            _bitmap = null;
            _staging = Array.Empty<byte>();
        }

        IntPtr core = _core;
        if (core == IntPtr.Zero) return;
        _core = IntPtr.Zero;

        // waylan_core_stop() joins the native GLib/ei/clipboard threads and
        // waylan_core_destroy() tears down PipeWire. Both can block for a long
        // time. StopAll() is reached from UI handlers, including loading-dialog
        // cancellation, so this must never run on the UI thread.
        _ = UiOffload.RunAsync(() =>
        {
            try
            {
                WaylanNative.waylan_core_stop(core);
                WaylanNative.waylan_core_set_frame_callback(core, null, IntPtr.Zero);
                WaylanNative.waylan_core_set_clipboard_callbacks(core, null, null, IntPtr.Zero);
                WaylanNative.waylan_core_destroy(core);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WaylanSession] shutdown failed: {ex.Message}");
            }
            finally
            {
                // The pinned delegates must stay alive until native code has
                // dropped its function pointers, so clear them only afterwards.
                _callbackPin = null;
                _clipboardOwnerCallbackPin = null;
                _clipboardTransferCallbackPin = null;
            }
        });
    }
}