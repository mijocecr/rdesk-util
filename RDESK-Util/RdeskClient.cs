namespace RDESK_Util;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using RDESK_Util.Helpers;



public sealed class RdeskClient : IDisposable
{
    private readonly string _host;
    private readonly int _controlPort;
    private readonly int _videoPort;
    private readonly string _token;
    private readonly object _sendLock = new();
    private readonly object _frameLock = new();
    private readonly SemaphoreSlim _clipboardSendLock = new(1, 1);

    private TcpClient? _tcpClient;
    private NetworkStream? _tcpStream;
    private UdpClient? _udpReceiver;
    private CancellationTokenSource? _cts;
    private Task? _udpLoopTask;
    private Task? _controlLoopTask;
    private uint _clipboardSequence;

    // JPEG decode used to run on the UI thread up to 24 times per second.
    // A single ordered worker decodes on a background thread and only posts
    // the finished BGRA buffer to the UI for the cheap bitmap copy.
    private readonly record struct DecodeJob(byte[] Jpeg, int Width, int Height);
    private Channel<DecodeJob>? _decodeChannel;
    private Task? _decodeWorker;

    // Estado de reensamblaje del frame activo
    private uint _currentFrameId;
    private int _currentWidth;
    private int _currentHeight;
    private int _currentFrameBytes;
    private int _expectedChunks;
    private int _receivedUniqueChunks;
    private byte[] _frameBuffer = Array.Empty<byte>();
    private bool[] _chunkSeen = Array.Empty<bool>();
    private uint _lastDisplayedFrameId;
    private bool _loggedDimensions;

    private WriteableBitmap? _bitmap;
    private bool _disposed;

    public RdeskClient(
        string host,
        int controlPort = RdeskProtocol.DefaultControlPort,
        int videoPort = RdeskProtocol.DefaultVideoPort,
        string token = "rdesk")
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Host cannot be empty.", nameof(host));

        _host = host;
        _controlPort = controlPort;
        _videoPort = videoPort;
        _token = token ?? string.Empty;
    }

    public event Action<WriteableBitmap>? FrameRendered;
    public event Action<RdeskClipboardSnapshot>? ClipboardReceived;
    public event Action<string>? Log;
    public long FramesReceived { get; private set; }
    public bool IsDisposed => _disposed;
    public uint RemoteWidth { get; private set; }
    public uint RemoteHeight { get; private set; }
    public uint RemoteCapabilities { get; private set; }
    public bool ClipboardEnabled => (RemoteCapabilities & RdeskCapabilities.Clipboard) != 0;

    public async Task ConnectAsync(CancellationToken externalCt = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cts != null) return;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);

        _decodeChannel = Channel.CreateBounded<DecodeJob>(new BoundedChannelOptions(3)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        _decodeWorker = Task.Run(() => DecodeWorkerLoopAsync(_cts.Token));

        _udpReceiver = new UdpClient(_videoPort);
        _udpReceiver.Client.ReceiveBufferSize = 4 * 1024 * 1024;

        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(_host, _controlPort, _cts.Token).ConfigureAwait(false);

        _tcpClient = tcp;
        _tcpStream = tcp.GetStream();

        await SendHelloAndReadServerHelloAsync(_tcpStream, _cts.Token).ConfigureAwait(false);

        _controlLoopTask = Task.Run(() => ReceiveControlLoopAsync(_cts.Token));
        _udpLoopTask = Task.Run(() => ReceiveVideoLoopAsync(_cts.Token));
        EmitLog($"Connected to {_host} (TCP:{_controlPort}, UDP:{_videoPort}).");
    }

    private async Task SendHelloAndReadServerHelloAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] helloOut = ArrayPool<byte>.Shared.Rent(64);
        try
        {
            int len = RdeskInputCodec.WriteHello(
                helloOut, RdeskRole.Client, 0, 0, RdeskCapabilities.Clipboard, _token);
            await stream.WriteAsync(helloOut.AsMemory(0, len), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(helloOut);
        }

        byte[] lenBuf = new byte[4];
        if (!await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false))
        {
            // Los hosts nuevos envian un byte con el motivo antes de cerrar.
            // ReadExactAsync deja ese primer byte en lenBuf[0] aunque falten los demas.
            switch ((RdeskRejectReason)lenBuf[0])
            {
                case RdeskRejectReason.TokenMismatch:
                    throw new InvalidOperationException(
                        $"Incorrect token on host {_host}. Adjust the token on the controlled machine and restart the host.");
                case RdeskRejectReason.VersionMismatch:
                    throw new InvalidOperationException(
                        $"Incompatible protocol version with host {_host}.");
                case RdeskRejectReason.BadHello:
                    throw new InvalidOperationException(
                        $"Host {_host} rejected the Hello (invalid format).");
                default:
                    throw new InvalidOperationException("Host closed the connection during the handshake.");
            }
        }

        uint msgLen = BinaryPrimitives.ReadUInt32LittleEndian(lenBuf);
        if (msgLen < 19 + RdeskProtocol.TokenBytes || msgLen > 4096)
            throw new InvalidOperationException($"Invalid Hello response ({msgLen} bytes).");

        byte[] payload = ArrayPool<byte>.Shared.Rent((int)msgLen);
        try
        {
            if (!await ReadExactAsync(stream, payload.AsMemory(0, (int)msgLen), ct).ConfigureAwait(false))
                throw new InvalidOperationException("Incomplete read of the host Hello.");

            if ((RdeskMessageType)payload[0] != RdeskMessageType.Hello)
                throw new InvalidOperationException("Expected a Hello message from the host.");

            ReadOnlySpan<byte> data = payload.AsSpan(1, (int)msgLen - 1);
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
            byte ver = data[4];
            if (magic != RdeskProtocol.Magic || ver != RdeskProtocol.Version)
                throw new InvalidOperationException($"Incompatible protocol (magic=0x{magic:X8}, ver={ver}).");

            // Payload: magic[0..4] ver[4] role[5] width[6..10] height[10..14] caps[14..18]
            RemoteWidth = BinaryPrimitives.ReadUInt32LittleEndian(data[6..10]);
            RemoteHeight = BinaryPrimitives.ReadUInt32LittleEndian(data[10..14]);
            RemoteCapabilities = BinaryPrimitives.ReadUInt32LittleEndian(data[14..18]);

            // Verificacion mutua del token compartido.
            string serverToken = RdeskInputCodec.ReadToken(data[18..(18 + RdeskProtocol.TokenBytes)]);
            if (!string.Equals(serverToken, _token, StringComparison.Ordinal))
                throw new InvalidOperationException("Incorrect host token.");

            EmitLog($"Handshake OK: {RemoteWidth}x{RemoteHeight}, caps=0x{RemoteCapabilities:X}");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    private async Task ReceiveVideoLoopAsync(CancellationToken ct)
    {
        UdpClient? udp = _udpReceiver;
        if (udp == null) return;

        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult res;
            try
            {
                res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            ProcessVideoDatagram(res.Buffer);
        }
    }

    private void ProcessVideoDatagram(ReadOnlySpan<byte> datagram)
    {
        if (!RdeskVideoChunkHeader.TryReadFrom(datagram, out RdeskVideoChunkHeader hdr))
            return;

        if (hdr.Width == 0 || hdr.Height == 0 || hdr.FrameBytes == 0 || hdr.ChunkCount == 0)
            return;
        if (hdr.Codec != RdeskProtocol.CodecJpeg || hdr.FrameBytes > 64 * 1024 * 1024)
            return;

        if (hdr.ChunkIndex >= hdr.ChunkCount)
            return;

        int headerSize = RdeskVideoChunkHeader.SizeInBytes;
        if (datagram.Length < headerSize + (int)hdr.PayloadLen)
            return;

        int expectedTotalBytes = (int)hdr.FrameBytes; // JPEG completo, no BGRA

        ReadOnlySpan<byte> chunkPayload = datagram.Slice(headerSize, (int)hdr.PayloadLen);
        int offset = hdr.ChunkIndex * RdeskProtocol.MaxUdpPayloadSize;
        if (offset < 0 || offset + chunkPayload.Length > expectedTotalBytes)
            return;

        byte[]? completedJpeg = null;
        int completedW = 0, completedH = 0;

        lock (_frameLock)
        {
            // Descartar frames ya mostrados o más antiguos que el actual
            if (hdr.FrameId <= _lastDisplayedFrameId)
                return;

            if (hdr.FrameId > _currentFrameId)
            {
                _currentFrameId = hdr.FrameId;
                // El Hello puede llegar antes del primer frame: tomar dimensiones reales aqui.
                RemoteWidth = hdr.Width;
                RemoteHeight = hdr.Height;
                if (!_loggedDimensions)
                {
                    _loggedDimensions = true;
                    EmitLog($"Remote dimensions: {hdr.Width}x{hdr.Height}");
                }
                _currentWidth = (int)hdr.Width;
                _currentHeight = (int)hdr.Height;
                _currentFrameBytes = (int)hdr.FrameBytes;
                _expectedChunks = hdr.ChunkCount;
                _receivedUniqueChunks = 0;

                if (_frameBuffer.Length < expectedTotalBytes)
                    _frameBuffer = new byte[expectedTotalBytes];

                if (_chunkSeen.Length < hdr.ChunkCount)
                    _chunkSeen = new bool[hdr.ChunkCount];
                else
                    Array.Clear(_chunkSeen, 0, hdr.ChunkCount);
            }
            else if (hdr.FrameId < _currentFrameId)
            {
                return;
            }

            if (!_chunkSeen[hdr.ChunkIndex])
            {
                _chunkSeen[hdr.ChunkIndex] = true;
                _receivedUniqueChunks++;
                chunkPayload.CopyTo(_frameBuffer.AsSpan(offset, chunkPayload.Length));

                if (_receivedUniqueChunks == _expectedChunks)
                {
                    _lastDisplayedFrameId = _currentFrameId;
                    FramesReceived++;
                    if (FramesReceived % 60 == 0)
                        EmitLog($"Frames received: {FramesReceived}");
                    completedJpeg = new byte[_currentFrameBytes];
                    Buffer.BlockCopy(_frameBuffer, 0, completedJpeg, 0, _currentFrameBytes);
                    completedW = _currentWidth;
                    completedH = _currentHeight;
                }
            }
        }

        if (completedJpeg != null && _decodeChannel != null)
        {
            // El canal acotado descarta los frames antiguos si el
            // decodificador se atrasa.
            _decodeChannel.Writer.TryWrite(
                new DecodeJob(completedJpeg, completedW, completedH));
        }
    }

    private async Task DecodeWorkerLoopAsync(CancellationToken ct)
    {
        Channel<DecodeJob> channel = _decodeChannel!;
        while (true)
        {
            DecodeJob job;
            try
            {
                job = await channel.Reader.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ChannelClosedException) { break; }

            byte[]? bgra = null;
            try
            {
                int stride = job.Width * 4;
                bgra = FrameCodec.DecodeBgra(job.Jpeg, job.Width, job.Height, stride);
            }
            catch
            {
                // A damaged frame must not stop the video pipeline.
            }

            if (bgra != null && !_disposed)
            {
                int w = job.Width, h = job.Height, stride = w * 4;
                Dispatcher.UIThread.Post(
                    () => ApplyDecodedFrame(bgra, w, h, stride),
                    DispatcherPriority.Render);
            }
        }
    }

    private unsafe void ApplyDecodedFrame(byte[] bgra, int w, int h, int stride)
    {
        if (_disposed) return;

        if (_bitmap == null || _bitmap.PixelSize.Width != w || _bitmap.PixelSize.Height != h)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(
                new PixelSize(w, h),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
        }

        using ILockedFramebuffer fb = _bitmap.Lock();
        int rowBytes = Math.Min(stride, fb.RowBytes);
        fixed (byte* src = bgra)
        {
            for (int y = 0; y < h; y++)
            {
                Buffer.MemoryCopy(
                    src + (y * stride),
                    (byte*)fb.Address + (y * fb.RowBytes),
                    fb.RowBytes,
                    rowBytes);
            }
        }

        FrameRendered?.Invoke(_bitmap);
    }

    public void SendPointerAbs(double normalizedX, double normalizedY)
    {
        SendPacket(span => RdeskInputCodec.WritePointerAbs(span, normalizedX, normalizedY));
    }

    public void SendPointerRel(double dx, double dy)
    {
        SendPacket(span => RdeskInputCodec.WritePointerRel(span, dx, dy));
    }

    public void SendButton(uint buttonCode, bool pressed)
    {
        SendPacket(span => RdeskInputCodec.WriteButton(span, buttonCode, pressed));
    }

    public void SendScrollDiscrete(int stepX, int stepY)
    {
        SendPacket(span => RdeskInputCodec.WriteScrollDiscrete(span, stepX, stepY));
    }

    public void SendKey(uint keyCode, bool pressed)
    {
        SendPacket(span => RdeskInputCodec.WriteKey(span, keyCode, pressed));
    }

    private void SendPacket(Func<Span<byte>, int> writer)
    {
        if (_disposed) return;

        lock (_sendLock)
        {
            NetworkStream? stream = _tcpStream;
            if (stream == null || _tcpClient is not { Connected: true })
                return;

            byte[] buf = ArrayPool<byte>.Shared.Rent(64);
            try
            {
                int len = writer(buf);
                stream.Write(buf.AsSpan(0, len));
            }
            catch (Exception ex)
            {
                EmitLog($"Error sending TCP input: {ex.Message}");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }
    }

    public async Task SendClipboardAsync(RdeskClipboardSnapshot snapshot, CancellationToken ct = default)
    {
        if (_disposed || !ClipboardEnabled || snapshot.Items.Count == 0) return;

        byte[] payload = RdeskClipboardCodec.Write(snapshot);
        if (payload.Length > RdeskProtocol.MaxTcpMessageBytes)
        {
            EmitLog("Clipboard snapshot is too large to send.");
            return;
        }

        byte[] frame = new byte[RdeskInputCodec.FramePrefixBytes + 1 + payload.Length];
        int len = RdeskInputCodec.WriteClipboard(frame, payload);

        await _clipboardSendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_sendLock)
            {
                NetworkStream? stream = _tcpStream;
                if (stream == null || _tcpClient is not { Connected: true }) return;
                stream.Write(frame, 0, len);
            }
            EmitLog($"Clipboard sent ({payload.Length} bytes).");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            EmitLog($"Error sending clipboard: {ex.Message}");
        }
        finally
        {
            _clipboardSendLock.Release();
        }
    }

    private async Task ReceiveControlLoopAsync(CancellationToken ct)
    {
        NetworkStream? stream = _tcpStream;
        if (stream == null) return;

        byte[] lenBuf = new byte[RdeskInputCodec.FramePrefixBytes];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false))
                    break;

                uint msgLen = BinaryPrimitives.ReadUInt32LittleEndian(lenBuf);
                if (msgLen < 1 || msgLen > RdeskProtocol.MaxTcpMessageBytes)
                {
                    EmitLog($"Invalid control message length ({msgLen}).");
                    break;
                }

                byte[] payload = new byte[(int)msgLen];
                if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
                    break;

                if ((RdeskMessageType)payload[0] == RdeskMessageType.Clipboard &&
                    RdeskClipboardCodec.TryRead(payload.AsSpan(1), out RdeskClipboardSnapshot snapshot))
                {
                    _clipboardSequence = Math.Max(_clipboardSequence, snapshot.Id);
                    ClipboardReceived?.Invoke(snapshot);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                EmitLog($"Control connection closed: {ex.Message}");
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

    private void EmitLog(string msg) => Log?.Invoke($"[Client] {msg}");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancellationTokenSource? cts = _cts;
        cts?.Cancel();

        try { _udpReceiver?.Dispose(); } catch { }
        try { _tcpStream?.Dispose(); } catch { }
        try { _tcpClient?.Dispose(); } catch { }

        // Joining the receive loops here froze the UI for up to two seconds.
        // Cancellation and socket disposal stop them; observe the loops and
        // release the CTS once they are done.
        _decodeChannel?.Writer.TryComplete();

        _bitmap?.Dispose();
        _bitmap = null;
        _clipboardSendLock.Dispose();

        Task udp = _udpLoopTask ?? Task.CompletedTask;
        Task control = _controlLoopTask ?? Task.CompletedTask;
        Task decode = _decodeWorker ?? Task.CompletedTask;
        _ = Task.WhenAll(udp, control, decode).ContinueWith(
            _ => cts?.Dispose(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        _cts = null;
    }
}