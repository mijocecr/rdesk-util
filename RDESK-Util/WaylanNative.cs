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
    Keyboard = 1u << 2
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal unsafe delegate void WaylanFrameCallback(
    byte* bgraData,
    uint width,
    uint height,
    int stride,
    long ptsNs,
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
    internal static extern IntPtr waylan_core_last_error(IntPtr core);

    internal static string GetLastError(IntPtr core)
    {
        IntPtr ptr = waylan_core_last_error(core);
        return ptr == IntPtr.Zero ? "Error desconocido" : (Marshal.PtrToStringUTF8(ptr) ?? "Error desconocido");
    }
}