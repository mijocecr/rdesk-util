using System;
using Avalonia.Input;

namespace RDESK_Util;

// Avalonia Key -> codigos evdev usados por libei / EIS.
internal static class InputMap
{
    public static uint ToEvdev(Key key) => key switch
    {
        Key.Escape => 1,
        Key.D1 => 2, Key.D2 => 3, Key.D3 => 4, Key.D4 => 5, Key.D5 => 6,
        Key.D6 => 7, Key.D7 => 8, Key.D8 => 9, Key.D9 => 10, Key.D0 => 11,
        Key.OemMinus => 12, Key.OemPlus => 13, Key.Back => 14, Key.Tab => 15,
        Key.Q => 16, Key.W => 17, Key.E => 18, Key.R => 19, Key.T => 20,
        Key.Y => 21, Key.U => 22, Key.I => 23, Key.O => 24, Key.P => 25,
        Key.OemOpenBrackets => 26, Key.OemCloseBrackets => 27, Key.Enter => 28,
        Key.LeftCtrl => 29,
        Key.A => 30, Key.S => 31, Key.D => 32, Key.F => 33, Key.G => 34,
        Key.H => 35, Key.J => 36, Key.K => 37, Key.L => 38,
        Key.OemSemicolon => 39, Key.OemQuotes => 40, Key.OemTilde => 41,
        Key.LeftShift => 42, Key.OemPipe => 43,
        Key.Z => 44, Key.X => 45, Key.C => 46, Key.V => 47, Key.B => 48,
        Key.N => 49, Key.M => 50, Key.OemComma => 51, Key.OemPeriod => 52,
        Key.OemQuestion => 53, Key.RightShift => 54,
        Key.LeftAlt => 56, Key.Space => 57, Key.CapsLock => 58,
        Key.F1 => 59, Key.F2 => 60, Key.F3 => 61, Key.F4 => 62,
        Key.F5 => 63, Key.F6 => 64, Key.F7 => 65, Key.F8 => 66,
        Key.F9 => 67, Key.F10 => 68, Key.F11 => 87, Key.F12 => 88,
        Key.RightCtrl => 97, Key.RightAlt => 100,
        Key.Home => 102, Key.Up => 103, Key.PageUp => 104,
        Key.Left => 105, Key.Right => 106, Key.End => 107, Key.Down => 108,
        Key.PageDown => 109, Key.Insert => 110, Key.Delete => 111,
        Key.LWin => 125, Key.RWin => 126,
        _ => 0
    };
}
