using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace RDESK_Util.Helpers;

/// <summary>
/// Sends desktop notifications through notify-send without blocking the caller.
/// Follows the same non-blocking pattern as the other -Util applications.
/// </summary>
public static class DesktopNotifier
{
    public static Action<string>? Logger { get; set; }

    private static readonly object Sync = new();
    private static readonly Lazy<bool> NotifySendAvailable = new(
        DetectNotifySend,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static string _lastMessage = string.Empty;
    private static DateTime _lastSent = DateTime.MinValue;

    public static void Show(
        string title,
        string message,
        string icon = "rdesk-util",
        int durationMs = 6000)
    {
        string key = title + "\n" + message;

        try
        {
            lock (Sync)
            {
                if (key == _lastMessage &&
                    (DateTime.UtcNow - _lastSent).TotalMilliseconds < 1000)
                    return;

                _lastMessage = key;
                _lastSent = DateTime.UtcNow;
            }

            _ = Task.Run(() =>
            {
                if (!NotifySendAvailable.Value)
                {
                    Log($"[Notification] {title}: {message}");
                    return;
                }

                SendCore(title, message, icon, durationMs);
            });
        }
        catch (Exception ex)
        {
            Log($"[Notification] {title}: {message} ({ex.Message})");
        }
    }

    private static void SendCore(string title, string message, string icon, int durationMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "notify-send",
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add("RDESK Util");
            psi.ArgumentList.Add("-t");
            psi.ArgumentList.Add(durationMs.ToString());
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add("normal");

            if (!string.IsNullOrWhiteSpace(icon))
            {
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(icon);
            }

            psi.ArgumentList.Add(title);
            psi.ArgumentList.Add(message);

            using var process = Process.Start(psi);
            if (process == null)
                return;

            if (!process.WaitForExit(3000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }
        }
        catch (Exception ex)
        {
            Log($"[Notification] {title}: {message} ({ex.Message})");
        }
    }

    private static bool DetectNotifySend()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "which",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("notify-send");

            using var process = Process.Start(psi);
            if (process == null)
                return false;

            if (!process.WaitForExit(2000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }

            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void Log(string text)
    {
        Logger?.Invoke(text);
        Debug.WriteLine(text);
    }
}
