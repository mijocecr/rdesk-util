using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using RDESK_Util.Helpers;

namespace RDESK_Util;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform;



public sealed class RdeskHost : IDisposable
{
    private readonly WaylanSession _session;
    private readonly int _controlPort;
    private readonly int _videoPort;
    private readonly string _token;
    private readonly int _maxFps;
    private readonly object _stateLock = new();
    private readonly object _hostSendLock = new();

    private TcpListener? _tcpListener;
    private UdpClient? _udpSender;
    private IPEndPoint? _clientVideoEndpoint;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;

    // JPEG encoding and UDP chunking used to run inline on the UI thread at
    // ~24 fps, starving the "waiting for a client" loading dialog. Frames are
    // copied on the UI thread and encoded/sent by a single ordered worker.
    private readonly record struct FrameJob(byte[] Bgra, int Width, int Height, int Stride);
    private Channel<FrameJob>? _frameChannel;
    private Task? _frameWorker;

    private readonly Dictionary<string, DateTime> _lastInputLog = new();
    private readonly Dictionary<string, byte[]> _clipboardData = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _clipboardLock = new();
    private readonly string _clipboardDirectory =
        Path.Combine(Path.GetTempPath(), "rdesk-util", "clipboard");

    private uint _frameCounter;
    private long _lastSendMs; // limitador de fps
    private uint _lastWidth;
    private uint _lastHeight;
    private NetworkStream? _clipboardStream;
    private uint _clientCapabilities;
    private uint _clipboardSequence;
    private string? _lastPushedFingerprint;
    private string? _lastRemoteFingerprint;
    private bool _disposed;

    public RdeskHost(
        WaylanSession session,
        int controlPort = RdeskProtocol.DefaultControlPort,
        int videoPort = RdeskProtocol.DefaultVideoPort,
        string token = "rdesk",
        int maxFps = 24)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _controlPort = controlPort;
        _videoPort = videoPort;
        _token = token ?? string.Empty;
        _maxFps = Math.Clamp(maxFps, 1, 60);
    }

    public event Action<string>? Log;

    /// <summary>
    /// Raised after a client passes token validation. The payload is the
    /// authenticated client's TCP endpoint.
    /// </summary>
    public event Action<IPEndPoint>? ClientConnected;

    public bool ClipboardEnabled =>
        _session.ClipboardSupported && (_clientCapabilities & RdeskCapabilities.Clipboard) != 0;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cts != null) return;

        _cts = new CancellationTokenSource();
        _udpSender = new UdpClient();
        _tcpListener = new TcpListener(IPAddress.Any, _controlPort);
        _tcpListener.Start();

        _frameChannel = Channel.CreateBounded<FrameJob>(new BoundedChannelOptions(3)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        _frameWorker = Task.Run(() => FrameWorkerLoopAsync(_cts.Token));

        _session.FrameRendered += OnFrameRendered;
        if (_session.ClipboardSupported)
        {
            _session.ClipboardOwnerChanged += OnClipboardOwnerChanged;
            _session.ClipboardTransferRequested += OnClipboardTransferRequested;
        }
        _acceptLoopTask = Task.Run(() => AcceptClientsLoopAsync(_cts.Token));

        EmitLog($"Host listening on TCP:{_controlPort} and UDP:{_videoPort}.");
    }

    private async Task AcceptClientsLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _tcpListener != null)
        {
            try
            {
                TcpClient client = await _tcpListener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;

                if (client.Client.RemoteEndPoint is IPEndPoint remoteEp)
                    EmitLog($"TCP connection from {remoteEp.Address}:{remoteEp.Port} (awaiting token).");

                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                EmitLog($"Error accepting TCP client: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        IPEndPoint? remoteEp = client.Client.RemoteEndPoint as IPEndPoint;
        NetworkStream? stream = null;
        using (client)
        {
            stream = client.GetStream();
            byte[] lenBuf = new byte[4];


            while (!ct.IsCancellationRequested && client.Connected)
            {
                if (!await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false))
                    break;

                uint msgLen = BinaryPrimitives.ReadUInt32LittleEndian(lenBuf);
                if (msgLen == 0 || msgLen > RdeskProtocol.MaxTcpMessageBytes)
                {
                    EmitLog($"Invalid TCP message length: {msgLen}");
                    break;
                }

                byte[] payload = ArrayPool<byte>.Shared.Rent((int)msgLen);
                try
                {
                    if (!await ReadExactAsync(stream, payload.AsMemory(0, (int)msgLen), ct).ConfigureAwait(false))
                        break;

                    ProcessMessage(stream, remoteEp, payload.AsSpan(0, (int)msgLen));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(payload);
                }
            }
        }

        // Al cerrar, dejar de enviar vídeo y clipboard a ese cliente.
        lock (_clipboardLock)
        {
            if (ReferenceEquals(_clipboardStream, stream))
                _clipboardStream = null;
        }

        lock (_stateLock)
        {
            if (remoteEp != null && _clientVideoEndpoint != null &&
                _clientVideoEndpoint.Address.Equals(remoteEp.Address))
                _clientVideoEndpoint = null;
        }

        EmitLog("Client TCP session closed.");
    }

    private void ProcessMessage(NetworkStream stream, IPEndPoint? remoteEp, ReadOnlySpan<byte> frame)
    {
        RdeskMessageType type = (RdeskMessageType)frame[0];
        ReadOnlySpan<byte> data = frame[1..];

        switch (type)
        {
            case RdeskMessageType.Hello:
                HandleHello(stream, remoteEp, data);
                break;

            case RdeskMessageType.PointerAbs when data.Length >= 16:
                double x = BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(data[0..8]));
                double y = BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(data[8..16]));
                uint w, h;
                lock (_stateLock)
                {
                    w = _lastWidth;
                    h = _lastHeight;
                }
                // libei espera pixeles logicos dentro de la region del dispositivo.
                if (w > 0 && h > 0)
                {
                    double px = Math.Clamp(x, 0.0, 1.0) * w;
                    double py = Math.Clamp(y, 0.0, 1.0) * h;
                    _session.SendPointerAbs(px, py);
                    LogInput("abs", $"Input abs ({px:F0}, {py:F0}) px");
                }
                break;

            case RdeskMessageType.PointerRel when data.Length >= 16:
                double dx = BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(data[0..8]));
                double dy = BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(data[8..16]));
                _session.SendPointerRel(dx, dy);
                LogInput("rel", $"Input rel ({dx:F1}, {dy:F1})");
                break;

            case RdeskMessageType.Button when data.Length >= 5:
                uint btnCode = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
                bool btnPressed = data[4] != 0;
                _session.SendButton(btnCode, btnPressed);
                LogInput("button", $"Input button 0x{btnCode:X} pressed={btnPressed}");
                break;

            case RdeskMessageType.ScrollDiscrete when data.Length >= 8:
                int stepX = BinaryPrimitives.ReadInt32LittleEndian(data[0..4]);
                int stepY = BinaryPrimitives.ReadInt32LittleEndian(data[4..8]);
                _session.SendScrollDiscrete(stepX, stepY);
                LogInput("scroll", $"Input scroll ({stepX}, {stepY})");
                break;

            case RdeskMessageType.Key when data.Length >= 5:
                uint keyCode = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
                bool keyPressed = data[4] != 0;
                _session.SendKey(keyCode, keyPressed);
                LogInput("key", $"Input key {keyCode} pressed={keyPressed}");
                break;

            case RdeskMessageType.Clipboard:
                if (ClipboardEnabled && RdeskClipboardCodec.TryRead(data, out RdeskClipboardSnapshot snapshot))
                {
                    _clipboardSequence = Math.Max(_clipboardSequence, snapshot.Id);
                    ApplyRemoteClipboard(snapshot);
                }
                break;
        }
    }

    private void HandleHello(NetworkStream stream, IPEndPoint? remoteEp, ReadOnlySpan<byte> data)
    {
        if (data.Length < 18 + RdeskProtocol.TokenBytes)
        {
            RejectHandshake(stream, "Hello too short.", RdeskRejectReason.BadHello);
            return;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
        byte ver = data[4];
        if (magic != RdeskProtocol.Magic || ver != RdeskProtocol.Version)
        {
            RejectHandshake(stream, $"Handshake rejected (magic=0x{magic:X8}, ver={ver}).",
                            RdeskRejectReason.VersionMismatch);
            return;
        }

        // Token compartido: evita que cualquiera en la LAN tome el control.
        string clientToken = RdeskInputCodec.ReadToken(data[18..(18 + RdeskProtocol.TokenBytes)]);
        if (!string.Equals(clientToken, _token, StringComparison.Ordinal))
        {
            RejectHandshake(stream, "Handshake rejected: incorrect token.",
                            RdeskRejectReason.TokenMismatch);
            return;
        }

        _clientCapabilities = BinaryPrimitives.ReadUInt32LittleEndian(data[14..18]);
        if (ClipboardEnabled)
        {
            lock (_clipboardLock)
            {
                _clipboardStream = stream;
            }
            EmitLog("Clipboard synchronization enabled.");
        }

        // Solo ahora, con token validado, se habilita el destino del vídeo.
        if (remoteEp != null)
        {
            lock (_stateLock)
            {
                _clientVideoEndpoint = new IPEndPoint(remoteEp.Address, _videoPort);
            }
            EmitLog($"Client authenticated from {remoteEp.Address}.");
            ClientConnected?.Invoke(remoteEp);
        }

        uint w, h;
        lock (_stateLock)
        {
            w = _lastWidth;
            h = _lastHeight;
        }

        // El Hello puede llegar antes del primer frame renderizado. Guardar las
        // dimensiones aqui evita descartar la entrada inicial (por ejemplo el
        // movimiento de 1 px que envia el cliente al conectar).
        if (w == 0 || h == 0)
        {
            w = (uint)_session.FrameWidth;
            h = (uint)_session.FrameHeight;
            lock (_stateLock)
            {
                _lastWidth = w;
                _lastHeight = h;
            }
        }

        byte[] helloBuf = ArrayPool<byte>.Shared.Rent(64);
        try
        {
            int written = RdeskInputCodec.WriteHello(
                helloBuf,
                RdeskRole.Host,
                w,
                h,
                _session.Capabilities,
                _token);
            stream.Write(helloBuf.AsSpan(0, written));
            stream.Flush();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(helloBuf);
        }

        if (ClipboardEnabled)
        {
            PushLocalClipboardToClient(new[]
            {
                "text/plain;charset=utf-8", "text/plain", "image/png",
                "application/vnd.portal.filetransfer"
            });
        }
    }

    private void OnClipboardOwnerChanged(string[] mimeTypes, bool sessionIsOwner)
    {
        if (sessionIsOwner || !ClipboardEnabled) return;
        PushLocalClipboardToClient(mimeTypes);
    }

    private void OnClipboardTransferRequested(string mimeType, uint serial)
    {
        byte[]? data = null;
        lock (_clipboardLock)
        {
            if (mimeType.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase) ||
                mimeType.Equals("UTF8_STRING", StringComparison.OrdinalIgnoreCase) ||
                mimeType.Equals("STRING", StringComparison.OrdinalIgnoreCase))
            {
                _clipboardData.TryGetValue("text/plain;charset=utf-8", out data);
            }
            else if (mimeType.Equals("image/png", StringComparison.OrdinalIgnoreCase))
            {
                _clipboardData.TryGetValue("image/png", out data);
            }
            else if (mimeType.Equals("application/vnd.portal.filetransfer", StringComparison.OrdinalIgnoreCase))
            {
                _clipboardData.TryGetValue("application/vnd.portal.filetransfer", out data);
            }
        }

        _session.AnswerClipboardTransfer(serial, data);
        if (_session.AnswerError is { Length: > 0 } error)
            EmitLog(error);
    }

    private void PushLocalClipboardToClient(IReadOnlyList<string> mimeTypes)
    {
        if (!ClipboardEnabled) return;

        var items = new List<RdeskClipboardItem>();

        bool handledFiles = false;
        if (HasMime(mimeTypes, "application/vnd.portal.filetransfer"))
        {
            byte[]? keyData = _session.ReadClipboard("application/vnd.portal.filetransfer");
            if (keyData is { Length: > 0 } && keyData.Length <= 4096)
            {
                string key = System.Text.Encoding.UTF8.GetString(keyData).Trim('\0');
                string[]? paths = _session.RetrieveFiles(key);
                if (paths is { Length: > 0 })
                {
                    var files = new List<RdeskClipboardFile>();
                    long total = 0;
                    foreach (string path in paths)
                    {
                        try
                        {
                            var info = new FileInfo(path);
                            if (!info.Exists || info.Length > RdeskProtocol.MaxClipboardBytes - total)
                                continue;
                            byte[] content = File.ReadAllBytes(path);
                            total += content.Length;
                            files.Add(new RdeskClipboardFile(info.Name, content));
                        }
                        catch (Exception ex)
                        {
                            EmitLog($"Clipboard file skipped: {ex.Message}");
                        }
                    }
                    if (files.Count > 0)
                    {
                        items.Add(new RdeskClipboardItem(
                            RdeskClipboardKind.Files, RdeskClipboardCodec.WriteFiles(files)));
                        handledFiles = true;
                    }
                }
            }
        }

        if (!handledFiles)
        {
            string? uriMime = FindMime(mimeTypes, "text/uri-list", "x-special/gnome-copied-files");
            if (uriMime != null)
            {
                byte[]? uriData = _session.ReadClipboard(uriMime);
                if (uriData is { Length: > 0 })
                {
                    List<RdeskClipboardFile> files = ReadFilesFromUriList(uriData);
                    if (files.Count > 0)
                    {
                        items.Add(new RdeskClipboardItem(
                            RdeskClipboardKind.Files, RdeskClipboardCodec.WriteFiles(files)));
                        handledFiles = true;
                    }
                }
            }
        }

        if (HasMime(mimeTypes, "image/png"))
        {
            byte[]? png = _session.ReadClipboard("image/png");
            if (png is { Length: > 0 } && png.Length <= RdeskProtocol.MaxClipboardBytes)
                items.Add(new RdeskClipboardItem(RdeskClipboardKind.ImagePng, png));
        }

        string? textMime = FindMime(mimeTypes, "text/plain;charset=utf-8", "text/plain", "UTF8_STRING", "STRING");
        if (textMime != null)
        {
            byte[]? text = _session.ReadClipboard(textMime);
            if (text is { Length: > 0 } && text.Length <= RdeskProtocol.MaxClipboardBytes)
                items.Add(new RdeskClipboardItem(RdeskClipboardKind.Text, text));
        }

        if (items.Count == 0) return;

        var snapshot = new RdeskClipboardSnapshot(Interlocked.Increment(ref _clipboardSequence), items);
        string fingerprint = snapshot.Fingerprint();
        lock (_clipboardLock)
        {
            if (fingerprint == _lastPushedFingerprint || fingerprint == _lastRemoteFingerprint)
                return;
        }
        if (!SendClipboardToClient(snapshot)) return;
        LogInput("clipboard", $"Clipboard sent to client ({Describe(items)}).");
    }

    private void ApplyRemoteClipboard(RdeskClipboardSnapshot snapshot)
    {
        string fingerprint = snapshot.Fingerprint();
        var data = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var mimes = new List<string>();

        RdeskClipboardItem? text = snapshot.Get(RdeskClipboardKind.Text);
        if (text != null && text.Data.Length > 0)
        {
            data["text/plain;charset=utf-8"] = text.Data;
            data["text/plain"] = text.Data;
            data["UTF8_STRING"] = text.Data;
            data["STRING"] = text.Data;
            mimes.Add("text/plain;charset=utf-8");
        }

        RdeskClipboardItem? image = snapshot.Get(RdeskClipboardKind.ImagePng);
        if (image != null && image.Data.Length > 0)
        {
            data["image/png"] = image.Data;
            mimes.Add("image/png");
        }

        RdeskClipboardItem? files = snapshot.Get(RdeskClipboardKind.Files);
        if (files != null &&
            RdeskClipboardCodec.TryReadFiles(files.Data, out List<RdeskClipboardFile> parsed) &&
            parsed.Count > 0)
        {
            try
            {
                Directory.CreateDirectory(_clipboardDirectory);
                var paths = new List<string>();
                foreach (RdeskClipboardFile file in parsed)
                {
                    string name = Path.GetFileName(file.Name);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string path = Path.Combine(_clipboardDirectory, name);
                    File.WriteAllBytes(path, file.Content);
                    paths.Add(path);
                }

                if (paths.Count > 0)
                {
                    string? key = _session.StartFileTransfer(paths);
                    if (!string.IsNullOrEmpty(key))
                    {
                        data["application/vnd.portal.filetransfer"] =
                            System.Text.Encoding.UTF8.GetBytes(key);
                        mimes.Add("application/vnd.portal.filetransfer");
                    }
                }
            }
            catch (Exception ex)
            {
                EmitLog($"Clipboard file transfer failed: {ex.Message}");
            }
        }

        if (mimes.Count == 0) return;

        lock (_clipboardLock)
        {
            _clipboardData.Clear();
            foreach (KeyValuePair<string, byte[]> pair in data)
                _clipboardData[pair.Key] = pair.Value;
            _lastRemoteFingerprint = fingerprint;
        }

        _session.SetClipboardSelection(mimes);
        LogInput("clipboard", $"Clipboard updated from client ({DescribeFromMimes(mimes)}).");
    }

    private bool SendClipboardToClient(RdeskClipboardSnapshot snapshot)
    {
        byte[] payload = RdeskClipboardCodec.Write(snapshot);
        if (payload.Length > RdeskProtocol.MaxTcpMessageBytes) return false;

        byte[] frame = new byte[RdeskInputCodec.FramePrefixBytes + 1 + payload.Length];
        RdeskInputCodec.WriteClipboard(frame, payload);

        NetworkStream? stream;
        lock (_clipboardLock)
        {
            stream = _clipboardStream;
        }
        if (stream == null) return false;

        try
        {
            lock (_hostSendLock)
            {
                stream.Write(frame, 0, frame.Length);
            }
            lock (_clipboardLock)
            {
                _lastPushedFingerprint = snapshot.Fingerprint();
            }
            return true;
        }
        catch (Exception ex)
        {
            EmitLog($"Error sending clipboard to client: {ex.Message}");
            lock (_clipboardLock)
            {
                if (ReferenceEquals(_clipboardStream, stream))
                    _clipboardStream = null;
            }
            return false;
        }
    }

    private static string? FindMime(IReadOnlyList<string> mimes, params string[] candidates)
    {
        foreach (string candidate in candidates)
        {
            foreach (string mime in mimes)
            {
                if (mime.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                    return mime;
            }
        }
        return null;
    }

    private static bool HasMime(IReadOnlyList<string> mimes, string candidate)
    {
        foreach (string mime in mimes)
        {
            if (mime.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string Describe(IReadOnlyList<RdeskClipboardItem> items)
    {
        var parts = new List<string>();
        foreach (RdeskClipboardItem item in items)
        {
            string name = item.Kind switch
            {
                RdeskClipboardKind.Text => "text",
                RdeskClipboardKind.ImagePng => "image",
                RdeskClipboardKind.Files => "files",
                _ => "unknown"
            };
            if (!parts.Contains(name)) parts.Add(name);
        }
        return string.Join(", ", parts);
    }

    private static string DescribeFromMimes(IReadOnlyList<string> mimes)
    {
        var parts = new List<string>();
        foreach (string mime in mimes)
        {
            string? name = mime switch
            {
                _ when mime.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase) => "text",
                _ when mime.Equals("image/png", StringComparison.OrdinalIgnoreCase) => "image",
                _ when mime.Equals("application/vnd.portal.filetransfer", StringComparison.OrdinalIgnoreCase) => "files",
                _ => null
            };
            if (name != null && !parts.Contains(name)) parts.Add(name);
        }
        return string.Join(", ", parts);
    }

    private unsafe void OnFrameRendered(WriteableBitmap bitmap)
    {
        if (_disposed || _udpSender == null || _frameChannel == null) return;

        // Limite de fps: el portal entrega ~24, pero no saturamos la LAN.
        long nowMs = Environment.TickCount64;
        long minInterval = 1000L / _maxFps;
        lock (_stateLock)
        {
            if (nowMs - _lastSendMs < minInterval) return;
            _lastSendMs = nowMs;
        }

        IPEndPoint? targetEp;
        lock (_stateLock)
        {
            targetEp = _clientVideoEndpoint;
        }
        if (targetEp == null) return;

        int width = bitmap.PixelSize.Width;
        int height = bitmap.PixelSize.Height;
        if (width <= 0 || height <= 0) return;

        // Solo la copia de pixeles ocurre en la UI; la codificación JPEG y los
        // envíos UDP van en un worker para no congelar el diálogo de carga.
        int stride = width * 4;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(stride * height);
        try
        {
            using ILockedFramebuffer fb = bitmap.Lock();
            int rowBytes = Math.Min(stride, fb.RowBytes);
            fixed (byte* dst = buffer)
            {
                for (int y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(
                        (byte*)fb.Address + (y * fb.RowBytes),
                        dst + (y * stride),
                        stride,
                        rowBytes);
                }
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            return;
        }

        // El canal acotado descarta automaticamente los frames antiguos si el
        // codificador se atrasa, para no acumular memoria ni latencia.
        if (!_frameChannel.Writer.TryWrite(new FrameJob(buffer, width, height, stride)))
            ArrayPool<byte>.Shared.Return(buffer);
    }

    private async Task FrameWorkerLoopAsync(CancellationToken ct)
    {
        Channel<FrameJob> channel = _frameChannel!;
        while (true)
        {
            FrameJob job;
            try
            {
                job = await channel.Reader.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ChannelClosedException) { break; }

            try
            {
                EncodeAndSend(job);
            }
            catch (Exception ex)
            {
                EmitLog($"Frame encode/send failed: {ex.Message}");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(job.Bgra);
            }
        }

        while (channel.Reader.TryRead(out FrameJob pending))
            ArrayPool<byte>.Shared.Return(pending.Bgra);
    }

    private unsafe void EncodeAndSend(FrameJob job)
    {
        if (_disposed || _udpSender == null) return;

        IPEndPoint? targetEp;
        lock (_stateLock)
        {
            targetEp = _clientVideoEndpoint;
        }
        if (targetEp == null) return;

        // Comprimir BGRA -> JPEG (~100-300 KB en vez de ~8 MB por frame).
        byte[]? jpeg = FrameCodec.EncodeJpeg(job.Bgra, job.Width, job.Height, job.Stride);
        if (jpeg == null) return;

        lock (_stateLock)
        {
            _lastWidth = (uint)job.Width;
            _lastHeight = (uint)job.Height;
        }

        uint frameId = Interlocked.Increment(ref _frameCounter);
        int frameBytes = jpeg.Length;
        int maxPayload = RdeskProtocol.MaxUdpPayloadSize;
        int chunkCount = (frameBytes + maxPayload - 1) / maxPayload;
        if (chunkCount > ushort.MaxValue) return;

        byte[] packet = ArrayPool<byte>.Shared.Rent(RdeskVideoChunkHeader.SizeInBytes + maxPayload);
        try
        {
            int offset = 0;
            for (ushort i = 0; i < chunkCount; i++)
            {
                int remaining = frameBytes - offset;
                int payloadLen = Math.Min(maxPayload, remaining);

                var header = new RdeskVideoChunkHeader
                {
                    FrameId = frameId,
                    Width = (uint)job.Width,
                    Height = (uint)job.Height,
                    FrameBytes = (uint)frameBytes,
                    ChunkIndex = i,
                    ChunkCount = (ushort)chunkCount,
                    PayloadLen = (uint)payloadLen,
                    Codec = RdeskProtocol.CodecJpeg
                };

                header.WriteTo(packet.AsSpan(0, RdeskVideoChunkHeader.SizeInBytes));
                Buffer.BlockCopy(jpeg, offset, packet, RdeskVideoChunkHeader.SizeInBytes, payloadLen);

                _udpSender.Send(packet, RdeskVideoChunkHeader.SizeInBytes + payloadLen, targetEp);
                offset += payloadLen;
            }

            LogInput("jpeg", $"JPEG {frameBytes / 1024} KB -> {chunkCount} UDP packets");
        }
        catch (SocketException)
        {
            // En UDP se toleran errores puntuales de envío sin frenar la captura
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[totalRead..], ct).ConfigureAwait(false);
            if (read == 0) return false;
            totalRead += read;
        }
        return true;
    }

    // Evita inundar la consola cuando llegan cientos de eventos por segundo.
    private void LogInput(string key, string msg)
    {
        DateTime now = DateTime.UtcNow;
        lock (_stateLock)
        {
            if (_lastInputLog.TryGetValue(key, out DateTime last) &&
                (now - last).TotalMilliseconds < 500)
                return;
            _lastInputLog[key] = now;
        }
        EmitLog(msg);
    }

    // Rechazo: enviar el motivo y cerrar TCP para que el cliente no espere el Hello.
    private void RejectHandshake(NetworkStream stream, string reason, RdeskRejectReason code)
    {
        EmitLog($"{reason} (code=0x{(byte)code:X2})");
        try
        {
            stream.WriteByte((byte)code);
            stream.Flush();
        }
        catch { }
        try { stream.Dispose(); } catch { }
    }

    private void EmitLog(string msg) => Log?.Invoke($"[Host] {msg}");

    private static List<RdeskClipboardFile> ReadFilesFromUriList(byte[] uriData)
    {
        string raw = System.Text.Encoding.UTF8.GetString(uriData);
        var files = new List<RdeskClipboardFile>();
        long total = 0;
        foreach (string line in raw.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            if (trimmed.Equals("copy", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("cut", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || !uri.IsFile)
                continue;
            try
            {
                string path = uri.LocalPath;
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > RdeskProtocol.MaxClipboardBytes - total)
                    continue;
                byte[] content = File.ReadAllBytes(path);
                total += content.Length;
                files.Add(new RdeskClipboardFile(info.Name, content));
            }
            catch
            {
                // Skip files we cannot read.
            }
        }
        return files;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _session.FrameRendered -= OnFrameRendered;
        _session.ClipboardOwnerChanged -= OnClipboardOwnerChanged;
        _session.ClipboardTransferRequested -= OnClipboardTransferRequested;
        lock (_clipboardLock)
        {
            _clipboardStream = null;
        }
        CancellationTokenSource? cts = _cts;
        cts?.Cancel();

        // Joining the accept/frame loops here froze the UI for up to a second
        // on disconnect. Cancellation plus socket disposal stops them on their
        // own; observe them and release the CTS when both have finished.
        _frameChannel?.Writer.TryComplete();

        try { _tcpListener?.Stop(); } catch { }
        try { _udpSender?.Dispose(); } catch { }

        Task acceptLoop = _acceptLoopTask ?? Task.CompletedTask;
        Task frameWorker = _frameWorker ?? Task.CompletedTask;
        _ = Task.WhenAll(acceptLoop, frameWorker).ContinueWith(
            _ => cts?.Dispose(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        _cts = null;
    }
}