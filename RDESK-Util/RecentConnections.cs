namespace RDESK_Util;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

// Destino guardado en la lista de conexion rapida.
internal sealed class RecentConnection
{
    public string Host { get; set; } = "";
    public string Token { get; set; } = "";
    public DateTime LastUsed { get; set; }

    public override string ToString() => $"{Host}   ·   {Token}";
}

// Persistencia simple en ~/.config/RDESK-Util/recent.json
internal static class RecentConnections
{
    private const int MaxEntries = 10;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RDESK-Util",
        "recent.json");

    public static List<RecentConnection> Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new List<RecentConnection>();

            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<List<RecentConnection>>(json)
                   ?? new List<RecentConnection>();
        }
        catch
        {
            // Un fichero corrupto no debe impedir arrancar la GUI.
            return new List<RecentConnection>();
        }
    }

    public static List<RecentConnection> AddOrUpdate(string host, string token)
    {
        List<RecentConnection> items = Load();
        items.RemoveAll(x =>
            string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Token, token, StringComparison.Ordinal));

        items.Insert(0, new RecentConnection
        {
            Host = host,
            Token = token,
            LastUsed = DateTime.UtcNow
        });

        if (items.Count > MaxEntries)
            items.RemoveRange(MaxEntries, items.Count - MaxEntries);

        Save(items);
        return items;
    }

    public static List<RecentConnection> Remove(RecentConnection item)
    {
        List<RecentConnection> items = Load();
        items.RemoveAll(x =>
            string.Equals(x.Host, item.Host, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Token, item.Token, StringComparison.Ordinal));
        Save(items);
        return items;
    }

    private static void Save(List<RecentConnection> items)
    {
        try
        {
            string? dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(
                FilePath,
                JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Persistencia opportunista: si no se puede escribir, seguimos.
        }
    }
}
