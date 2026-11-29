using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace RDESK_Util.Helpers;

public sealed record LanStatus(string HostName, string Ip, bool Up, int? LatencyMs);

public sealed record TailscaleStatus(bool Installed, bool Connected, string Ip, string State);

/// <summary>
/// Read-only probes for the two header cards. Every probe is deliberately
/// bounded in time so it can be run on a background thread without ever
/// blocking the UI.
/// </summary>
public static class NetworkStatusHelper
{
    public static LanStatus GetLan()
    {
        string hostName = GetHostName();
        string ip = GetLocalIPv4();
        IPAddress? gateway = GetDefaultGateway();
        int? latency = gateway is null ? null : PingGateway(gateway);

        bool up = !string.IsNullOrWhiteSpace(ip) &&
                  !string.Equals(ip, "127.0.0.1", StringComparison.Ordinal) &&
                  (gateway is null || latency is not null);

        return new LanStatus(hostName, ip, up, latency);
    }

    public static TailscaleStatus GetTailscale()
    {
        if (!CommandExists("tailscale"))
            return new TailscaleStatus(false, false, string.Empty, "Not installed");

        var result = Run("tailscale", new[] { "status", "--json" }, 4000);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Stdout))
        {
            string service = GetServiceState();
            string state = string.Equals(service, "active", StringComparison.OrdinalIgnoreCase)
                ? "Not connected"
                : "Service stopped";
            return new TailscaleStatus(true, false, string.Empty, state);
        }

        try
        {
            using var doc = JsonDocument.Parse(result.Stdout);
            JsonElement root = doc.RootElement;

            string backend = root.TryGetProperty("BackendState", out var b)
                ? b.GetString() ?? string.Empty
                : string.Empty;

            string ip = string.Empty;
            if (root.TryGetProperty("TailscaleIPs", out var ips) &&
                ips.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in ips.EnumerateArray())
                {
                    string? candidate = item.GetString();
                    if (!string.IsNullOrWhiteSpace(candidate) &&
                        candidate.Contains('.') &&
                        IPAddress.TryParse(candidate, out _))
                    {
                        ip = candidate;
                        break;
                    }
                }
            }

            bool connected = backend.Equals("Running", StringComparison.OrdinalIgnoreCase) &&
                             ip.Length > 0;
            string state = connected
                ? "Connected"
                : backend.Length > 0 ? backend : "Unknown state";

            return new TailscaleStatus(true, connected, ip, state);
        }
        catch
        {
            return new TailscaleStatus(true, false, string.Empty, "Status unavailable");
        }
    }

    private static string GetHostName()
    {
        try { return Dns.GetHostName(); }
        catch { return Environment.MachineName; }
    }

    private static string GetLocalIPv4()
    {
        // UDP Connect() only selects the route; it does not send any packet.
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

    private static IPAddress? GetDefaultGateway()
    {
        // /proc/net/route stores the gateway as a little-endian 32-bit value
        // in hexadecimal. The default route has destination 00000000.
        try
        {
            foreach (string line in File.ReadLines("/proc/net/route").Skip(1))
            {
                string[] columns = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                if (columns.Length < 3 ||
                    columns[1] != "00000000" ||
                    columns[2] == "00000000")
                    continue;

                byte[] bytes = Convert.FromHexString(columns[2]);
                if (bytes.Length != 4)
                    continue;

                Array.Reverse(bytes);
                return new IPAddress(bytes);
            }
        }
        catch { }

        return null;
    }

    private static int? PingGateway(IPAddress gateway)
    {
        try
        {
            using var ping = new Ping();
            PingReply reply = ping.Send(gateway, 1000);
            return reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : null;
        }
        catch
        {
            return null;
        }
    }

    private static string GetServiceState()
    {
        var result = Run("systemctl", new[] { "is-active", "tailscaled" }, 2000);
        return result.ExitCode == 0 ? result.Stdout.Trim() : "inactive";
    }

    private static bool CommandExists(string command)
    {
        var result = Run("which", new[] { command }, 2000);
        return result.ExitCode == 0;
    }

    private static ProcessResult Run(string fileName, string[] arguments, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.Environment["LC_ALL"] = "C";
            foreach (string argument in arguments)
                psi.ArgumentList.Add(argument);

            using var process = Process.Start(psi);
            if (process == null)
                return new ProcessResult(-1, string.Empty, $"could not start {fileName}");

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new ProcessResult(-1, string.Empty, $"{fileName} timed out");
            }

            return new ProcessResult(
                process.ExitCode,
                stdoutTask.GetAwaiter().GetResult(),
                stderrTask.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return new ProcessResult(-1, string.Empty, ex.Message);
        }
    }

    private sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);
}
