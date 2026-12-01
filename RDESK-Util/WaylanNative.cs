using System;
using System.Runtime.InteropServices;

namespace RDESK_Util;

public enum WaylanStatus
{
    Ok = 0,
    InvalidArg = -1,
    PortalDenied = -2,
    PortalFailed = -3,
    PipeWireFailed = -4,
    LibEiFailed = -5,
    NoDevice = -6,
    NotStarted = -7,
    AlreadyStarted = -8
}

[Flags]
public enum WaylanCapabilities : uint
{
    None = 0,
    PointerRel = 1u << 0,
    PointerAbs = 1u << 1,
    Keyboard = 1u << 2,
    Clipboard = 1u << 3
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal unsafe delegate void WaylanFrameCallback(
    byte* bgraData,
    uint width,
    uint height,
    int stride,
    long ptsNs,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal unsafe delegate void WaylanClipboardOwnerChangedCallback(
    IntPtr mimeTypes,
    nuint mimeCount,
    [MarshalAs(UnmanagedType.I1)] bool sessionIsOwner,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal unsafe delegate void WaylanClipboardTransferCallback(
    IntPtr mimeType,
    uint serial,
    IntPtr userData);

internal static class WaylanNative
{
    private const string LibName = "waylan_core";

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr waylan_core_create();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void waylan_core_destroy(IntPtr core);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_set_frame_callback(
        IntPtr core,
        WaylanFrameCallback? callback,
        IntPtr userData);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_start(IntPtr core);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_stop(IntPtr core);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint waylan_core_get_capabilities(IntPtr core);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_send_pointer_motion_rel(
        IntPtr core, double dx, double dy);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_send_pointer_motion_abs(
        IntPtr core, double x, double y);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_send_pointer_button(
        IntPtr core, uint buttonCode, [MarshalAs(UnmanagedType.I1)] bool pressed);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_send_pointer_scroll_discrete(
        IntPtr core, int stepX, int stepY);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_send_key(
        IntPtr core, uint keyCode, [MarshalAs(UnmanagedType.I1)] bool pressed);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_set_clipboard_callbacks(
        IntPtr core,
        WaylanClipboardOwnerChangedCallback? ownerChanged,
        WaylanClipboardTransferCallback? transfer,
        IntPtr userData);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint waylan_core_get_clipboard_capabilities(IntPtr core);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe WaylanStatus waylan_core_read_selection(
        IntPtr core,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string mimeType,
        out IntPtr data,
        out nuint len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void waylan_core_free(IntPtr ptr);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WaylanStatus waylan_core_answer_selection(
        IntPtr core, uint serial, IntPtr data, nuint len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe WaylanStatus waylan_core_set_selection(
        IntPtr core, IntPtr mimeTypes, nuint mimeCount);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe WaylanStatus waylan_core_start_file_transfer(
        IntPtr core, IntPtr paths, nuint pathCount, out IntPtr key);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe WaylanStatus waylan_core_retrieve_files(
        IntPtr core,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string key,
        out IntPtr paths,
        out nuint count);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void waylan_core_free_strings(IntPtr strv, nuint count);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr waylan_core_last_error(IntPtr core);

    internal static string GetLastError(IntPtr core)
    {
        IntPtr ptr = waylan_core_last_error(core);
        return ptr == IntPtr.Zero ? "Unknown error" : (Marshal.PtrToStringUTF8(ptr) ?? "Unknown error");
    }
}