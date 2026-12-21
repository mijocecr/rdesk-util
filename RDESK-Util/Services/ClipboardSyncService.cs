namespace RDESK_Util.Services;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RDESK_Util.Helpers;

/// <summary>
/// Mirrors the local clipboard to the remote host while a client session is
/// active. Text, PNG images and files are supported; activation is automatic
/// when both peers advertise the clipboard capability.
/// </summary>
internal sealed class ClipboardSyncService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private readonly IClipboard _clipboard;
    private readonly IStorageProvider _storageProvider;
    private readonly RdeskClient _client;
    private readonly Action<string> _log;
    private readonly DispatcherTimer _timer;
    private readonly string _receiveDirectory =
        Path.Combine(Path.GetTempPath(), "rdesk-util", "clipboard-received");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _lastFingerprint;
    private Bitmap? _appliedBitmap;
    private uint _sequence;
    private bool _syncing;
    private bool _disposed;

    public ClipboardSyncService(Window window, RdeskClient client, Action<string> log)
    {
        _clipboard = window.Clipboard ?? throw new InvalidOperationException("Clipboard is unavailable.");
        _storageProvider = window.StorageProvider;
        _client = client;
        _log = log;

        _timer = new DispatcherTimer { Interval = PollInterval };
        _timer.Tick += (_, _) => _ = PollAsync();
        _timer.Start();
    }

    private async Task PollAsync()
    {
        if (_disposed || _syncing || _client.IsDisposed || !_client.ClipboardEnabled)
            return;

        await _gate.WaitAsync();
        _syncing = true;
        try
        {
            RdeskClipboardSnapshot? snapshot = await ReadLocalSnapshotAsync().ConfigureAwait(true);
            if (snapshot == null || snapshot.Items.Count == 0) return;

            string fingerprint = snapshot.Fingerprint();
            if (fingerprint == _lastFingerprint) return;

            snapshot.Id = Interlocked.Increment(ref _sequence);
            await _client.SendClipboardAsync(snapshot).ConfigureAwait(true);
            _lastFingerprint = fingerprint;
        }
        catch (Exception ex)
        {
            _log($"[Client] Clipboard read failed: {ex.Message}");
        }
        finally
        {
            _syncing = false;
            _gate.Release();
        }
    }

    private async Task<RdeskClipboardSnapshot?> ReadLocalSnapshotAsync()
    {
        using IAsyncDataTransfer? data = await _clipboard.TryGetDataAsync().ConfigureAwait(true);
        if (data == null) return null;

        var items = new List<RdeskClipboardItem>();

        string? text = await data.TryGetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(text))
            items.Add(new RdeskClipboardItem(
                RdeskClipboardKind.Text, Encoding.UTF8.GetBytes(text)));

        Bitmap? bitmap = await data.TryGetBitmapAsync().ConfigureAwait(true);
        if (bitmap != null)
        {
            try
            {
                using var stream = new MemoryStream();
#pragma warning disable CS0618
                bitmap.Save(stream);
#pragma warning restore CS0618
                byte[] png = stream.ToArray();
                if (png.Length > 0 && png.Length <= RdeskProtocol.MaxClipboardBytes)
                    items.Add(new RdeskClipboardItem(RdeskClipboardKind.ImagePng, png));
            }
            catch (Exception ex)
            {
                _log($"[Client] Clipboard image skipped: {ex.Message}");
            }
            finally
            {
                // Avoid disposing bitmaps owned by the current clipboard/application state.
                if (!ReferenceEquals(bitmap, _appliedBitmap))
                    bitmap.Dispose();
            }
        }

        IStorageItem[]? files = await data.TryGetFilesAsync().ConfigureAwait(true);
        if (files is { Length: > 0 })
        {
            var payloads = new List<RdeskClipboardFile>();
            long total = 0;
            foreach (IStorageItem item in files)
            {
                string? path = item.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path)) continue;
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > RdeskProtocol.MaxClipboardBytes - total)
                        continue;
                    byte[] content = await UiOffload.ReadFileAsync(path).ConfigureAwait(true);
                    total += content.Length;
                    payloads.Add(new RdeskClipboardFile(info.Name, content));
                }
                catch (Exception ex)
                {
                    _log($"[Client] Clipboard file skipped: {ex.Message}");
                }
            }
            if (payloads.Count > 0)
            {
                items.Add(new RdeskClipboardItem(
                    RdeskClipboardKind.Files, RdeskClipboardCodec.WriteFiles(payloads)));
            }
        }

        return items.Count == 0 ? null : new RdeskClipboardSnapshot(0, items);
    }

    public void OnRemoteClipboard(RdeskClipboardSnapshot snapshot)
    {
        if (_disposed) return;
        _lastFingerprint = snapshot.Fingerprint();
        _ = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await ApplyRemoteSnapshotAsync(snapshot).ConfigureAwait(true);
        });
    }

    private async Task ApplyRemoteSnapshotAsync(RdeskClipboardSnapshot snapshot)
    {
        if (_disposed) return;

        await _gate.WaitAsync();
        try
        {
            var transfer = new DataTransfer();

            RdeskClipboardItem? text = snapshot.Get(RdeskClipboardKind.Text);
            if (text != null && text.Data.Length > 0)
                transfer.Add(DataTransferItem.CreateText(Encoding.UTF8.GetString(text.Data)));

            RdeskClipboardItem? image = snapshot.Get(RdeskClipboardKind.ImagePng);
            if (image != null && image.Data.Length > 0)
            {
                try
                {
                    var bitmap = await UiOffload.RunAsync(
                        () => new Bitmap(new MemoryStream(image.Data))).ConfigureAwait(true);
                    _appliedBitmap?.Dispose();
                    _appliedBitmap = bitmap;
                    var bitmapItem = new DataTransferItem();
                    bitmapItem.SetBitmap(bitmap);
                    transfer.Add(bitmapItem);
                }
                catch (Exception ex)
                {
                    _log($"[Client] Clipboard image could not be decoded: {ex.Message}");
                }
            }

            RdeskClipboardItem? files = snapshot.Get(RdeskClipboardKind.Files);
            if (files != null &&
                RdeskClipboardCodec.TryReadFiles(files.Data, out List<RdeskClipboardFile> parsed))
            {
                try
                {
                    Directory.CreateDirectory(_receiveDirectory);
                    foreach (RdeskClipboardFile file in parsed)
                    {
                        string name = Path.GetFileName(file.Name);
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string path = Path.Combine(_receiveDirectory, name);
                        await UiOffload.WriteFileAsync(path, file.Content).ConfigureAwait(true);
                        IStorageItem? storage = await _storageProvider
                            .TryGetFileFromPathAsync(path).ConfigureAwait(true);
                        if (storage != null)
                            transfer.Add(DataTransferItem.CreateFile(storage));
                    }
                }
                catch (Exception ex)
                {
                    _log($"[Client] Clipboard files could not be restored: {ex.Message}");
                }
            }

            if (transfer.Items.Count == 0) return;

            await _clipboard.SetDataAsync(transfer).ConfigureAwait(true);

            // Avalonia/X11 may normalize the data (for example trailing NULs).
            // Re-read what is actually on the clipboard so the poller never
            // sends the same content straight back to the host.
            RdeskClipboardSnapshot? applied = await ReadLocalSnapshotAsync().ConfigureAwait(true);
            _lastFingerprint = applied?.Fingerprint() ?? snapshot.Fingerprint();
            _log("[Client] Clipboard received and applied.");
        }
        catch (Exception ex)
        {
            _log($"[Client] Clipboard apply failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _appliedBitmap?.Dispose();
        _appliedBitmap = null;
        _gate.Dispose();
    }
}
