namespace RDESK_Util;

using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;



internal static class RdeskProtocol
{
    internal const uint Magic = 0x31554452; // "RDU1" en little-endian
    internal const byte Version = 2;               // sube al cambiar el formato
    internal const int DefaultControlPort = 47890; // TCP: handshake + input
    internal const int DefaultVideoPort = 47891;   // UDP: fragmentos de frame
    internal const int MaxUdpPayloadSize = 1300;   // por debajo del MTU (1500)
    internal const int TokenBytes = 32;            // token UTF-8 relleno de ceros
    internal const byte CodecJpeg = 1;             // 0 = BGRA crudo, 1 = JPEG
    internal const int MaxTcpMessageBytes = 80 * 1024 * 1024;
    internal const int MaxClipboardBytes = 64 * 1024 * 1024;
}

// Compatibilidad: el formato del Hello no cambia, solo se anuncia un flag nuevo.
internal static class RdeskCapabilities
{
    internal const uint Clipboard = 1u << 3;
}

internal enum RdeskRole : byte
{
    Host = 1,
    Client = 2
}

internal enum RdeskMessageType : byte
{
    Hello = 1,
    PointerAbs = 2,
    PointerRel = 3,
    Button = 4,
    ScrollDiscrete = 5,
    Key = 6,
    Clipboard = 7
}

// El host envia un byte con el motivo antes de cerrar TCP en el handshake.
// No cambia el formato del Hello, asi que sigue siendo compatible con v2.
internal enum RdeskRejectReason : byte
{
    TokenMismatch = 0xF1,
    BadHello = 0xF2,
    VersionMismatch = 0xF3
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct RdeskVideoChunkHeader
{
    public const int SizeInBytes = 25;

    public uint FrameId;
    public uint Width;
    public uint Height;
    public uint FrameBytes;  // tamaño total del JPEG (sustituye al stride)
    public ushort ChunkIndex;
    public ushort ChunkCount;
    public uint PayloadLen;
    public byte Codec;

    public void WriteTo(Span<byte> dst)
    {
        if (dst.Length < SizeInBytes)
            throw new ArgumentException($"At least {SizeInBytes} bytes are required.", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], FrameId);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[4..8], Width);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[8..12], Height);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[12..16], FrameBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(dst[16..18], ChunkIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(dst[18..20], ChunkCount);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[20..24], PayloadLen);
        dst[24] = Codec;
    }

    public static bool TryReadFrom(ReadOnlySpan<byte> src, out RdeskVideoChunkHeader header)
    {
        header = default;
        if (src.Length < SizeInBytes)
            return false;

        header.FrameId = BinaryPrimitives.ReadUInt32LittleEndian(src[0..4]);
        header.Width = BinaryPrimitives.ReadUInt32LittleEndian(src[4..8]);
        header.Height = BinaryPrimitives.ReadUInt32LittleEndian(src[8..12]);
        header.FrameBytes = BinaryPrimitives.ReadUInt32LittleEndian(src[12..16]);
        header.ChunkIndex = BinaryPrimitives.ReadUInt16LittleEndian(src[16..18]);
        header.ChunkCount = BinaryPrimitives.ReadUInt16LittleEndian(src[18..20]);
        header.PayloadLen = BinaryPrimitives.ReadUInt32LittleEndian(src[20..24]);
        header.Codec = src[24];
        return true;
    }
}

internal static class RdeskInputCodec
{
    // Formato de cada frame TCP: [uint32 Length][byte Type][Payload...]
    internal const int FramePrefixBytes = 4;

    // Hello: magic(4) ver(1) role(1) w(4) h(4) caps(4) token(32) = 50 bytes de payload.
    internal static int WriteHello(Span<byte> dst, RdeskRole role, uint width, uint height,
                                   uint capabilities, string token)
    {
        const int payloadSize = 18 + RdeskProtocol.TokenBytes;
        int totalSize = FramePrefixBytes + 1 + payloadSize;
        if (dst.Length < totalSize)
            throw new ArgumentException($"Insufficient buffer ({totalSize} bytes).", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], (uint)(1 + payloadSize));
        dst[4] = (byte)RdeskMessageType.Hello;
        BinaryPrimitives.WriteUInt32LittleEndian(dst[5..9], RdeskProtocol.Magic);
        dst[9] = RdeskProtocol.Version;
        dst[10] = (byte)role;
        BinaryPrimitives.WriteUInt32LittleEndian(dst[11..15], width);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[15..19], height);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[19..23], capabilities);
        WriteToken(dst[23..55], token);
        return totalSize;
    }

    // Token de longitud fija: simple y sin ambiguity de offsets.
    internal static void WriteToken(Span<byte> dst, string token)
    {
        dst.Clear();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(token ?? string.Empty);
        bytes.AsSpan(0, Math.Min(bytes.Length, dst.Length)).CopyTo(dst);
    }

    internal static string ReadToken(ReadOnlySpan<byte> src)
    {
        int len = src.IndexOf((byte)0);
        return System.Text.Encoding.UTF8.GetString(len < 0 ? src : src[..len]);
    }

    internal static int WritePointerAbs(Span<byte> dst, double x, double y)
    {
        // 4 (len) + 1 (type) + 8 (x) + 8 (y) = 21 bytes
        const int totalSize = 21;
        if (dst.Length < totalSize)
            throw new ArgumentException($"Insufficient buffer ({totalSize} bytes).", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], 17);
        dst[4] = (byte)RdeskMessageType.PointerAbs;
        BinaryPrimitives.WriteUInt64LittleEndian(dst[5..13], BitConverter.DoubleToUInt64Bits(x));
        BinaryPrimitives.WriteUInt64LittleEndian(dst[13..21], BitConverter.DoubleToUInt64Bits(y));
        return totalSize;
    }

    internal static int WritePointerRel(Span<byte> dst, double dx, double dy)
    {
        const int totalSize = 21;
        if (dst.Length < totalSize)
            throw new ArgumentException($"Insufficient buffer ({totalSize} bytes).", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], 17);
        dst[4] = (byte)RdeskMessageType.PointerRel;
        BinaryPrimitives.WriteUInt64LittleEndian(dst[5..13], BitConverter.DoubleToUInt64Bits(dx));
        BinaryPrimitives.WriteUInt64LittleEndian(dst[13..21], BitConverter.DoubleToUInt64Bits(dy));
        return totalSize;
    }

    internal static int WriteButton(Span<byte> dst, uint buttonCode, bool pressed)
    {
        // 4 (len) + 1 (type) + 4 (code) + 1 (pressed) = 10 bytes
        const int totalSize = 10;
        if (dst.Length < totalSize)
            throw new ArgumentException($"Insufficient buffer ({totalSize} bytes).", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], 6);
        dst[4] = (byte)RdeskMessageType.Button;
        BinaryPrimitives.WriteUInt32LittleEndian(dst[5..9], buttonCode);
        dst[9] = pressed ? (byte)1 : (byte)0;
        return totalSize;
    }

    internal static int WriteScrollDiscrete(Span<byte> dst, int stepX, int stepY)
    {
        // 4 (len) + 1 (type) + 4 (stepX) + 4 (stepY) = 13 bytes
        const int totalSize = 13;
        if (dst.Length < totalSize)
            throw new ArgumentException($"Insufficient buffer ({totalSize} bytes).", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], 9);
        dst[4] = (byte)RdeskMessageType.ScrollDiscrete;
        BinaryPrimitives.WriteInt32LittleEndian(dst[5..9], stepX);
        BinaryPrimitives.WriteInt32LittleEndian(dst[9..13], stepY);
        return totalSize;
    }

    internal static int WriteKey(Span<byte> dst, uint keyCode, bool pressed)
    {
        const int totalSize = 10;
        if (dst.Length < totalSize)
            throw new ArgumentException($"Insufficient buffer ({totalSize} bytes).", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], 6);
        dst[4] = (byte)RdeskMessageType.Key;
        BinaryPrimitives.WriteUInt32LittleEndian(dst[5..9], keyCode);
        dst[9] = pressed ? (byte)1 : (byte)0;
        return totalSize;
    }

    internal static int WriteClipboard(Span<byte> dst, ReadOnlySpan<byte> payload)
    {
        int totalSize = FramePrefixBytes + 1 + payload.Length;
        if (dst.Length < totalSize)
            throw new ArgumentException($"Insufficient buffer ({totalSize} bytes).", nameof(dst));

        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], (uint)(1 + payload.Length));
        dst[4] = (byte)RdeskMessageType.Clipboard;
        payload.CopyTo(dst[5..]);
        return totalSize;
    }
}